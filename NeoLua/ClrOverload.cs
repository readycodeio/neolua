using System;
using System.Collections.Generic;
using System.Dynamic;
using System.Linq;
using System.Reflection;

namespace Neo.IronLua
{
	// C# 12.6.4, for CLR arguments whose types are known at binding time.
	// An applicable candidate keeps its closed parameter types in argument order.
	internal sealed class ClrOverload
	{
		private readonly MemberInfo declaration;
		private readonly Type[] targets;
		private readonly bool extension;
		private readonly bool expanded;
		private readonly bool defaults;
		private readonly ParameterInfo[] parameters;

		private ClrOverload(MemberInfo declaration, MemberInfo member, Type[] targets, bool extension,
			bool expanded, bool defaults, ParameterInfo[] parameters)
		{
			this.declaration = declaration;
			Member = member;
			this.targets = targets;
			this.extension = extension;
			this.expanded = expanded;
			this.defaults = defaults;
			this.parameters = parameters;
		}

		internal MemberInfo Member { get; }

		internal static ClrOverload TryCreate(MemberInfo declaration, MemberInfo member,
			ParameterInfo[] parameters, CallInfo call, Type[] arguments, Type receiver, LuaReference[] references)
		{
			var extension = receiver != null && member is MethodInfo { IsStatic: true };
			var offset = extension ? 1 : 0;
			var count = arguments.Length + offset;
			var names = call.ArgumentNames;
			var positional = count - names.Count;
			var pack = parameters.Length > 0 && parameters[^1].IsParamArray();
			if (count > parameters.Length && (!pack || names.Count > 0))
				return null;

			var targets = new Type[count];
			var defaults = false;
			var expanded = false;
			for (var p = 0; p < parameters.Length; p++)
			{
				var parameter = parameters[p];
				var type = parameter.ParameterType;
				// Marker matching happens before ranking. Compare the underlying
				// element types for both writable and readonly parameters.
				if (type.IsByRef)
					type = type.GetElementType();

				var index = p;
				if (p >= positional)
				{
					var named = names.IndexOf(parameter.Name);
					if (named < 0 && parameter.IsOptional)
					{
						defaults = true;
						continue;
					}
					if (named < 0 && pack && p == parameters.Length - 1)
					{
						expanded = true;
						continue;
					}
					if (named < 0)
						return null;
					index = positional + named;
				}

				var source = extension && index == 0 ? receiver : arguments[index - offset];
				if (LuaEmit.RequiresReference(parameter))
				{
					var slot = references[index - offset];
					if (slot.StorageType != typeof(object) && slot.StorageType != type)
						return null;
					if (parameter.IsOut && !parameter.IsIn)
					{
						// The previous contents of an out variable are irrelevant.
						targets[index] = parameter.ParameterType;
						continue;
					}
					// A CLR numeric conversion would create a different location.
					// Only a Lua integer can adapt its width for the duration of a call.
					if (slot.IsLuaInteger
						? type.IsEnum || Type.GetTypeCode(type) is < TypeCode.SByte or > TypeCode.UInt64
						: !type.IsAssignableFrom(source))
						return null;
					targets[index] = type;
					continue;
				}
				if (pack && p == parameters.Length - 1 && names.Count == 0 &&
					(count != parameters.Length || !CanConvert(source, type)))
				{
					expanded = true;
					var element = type.GetElementType();
					for (var i = p; i < count; i++)
					{
						if (!CanConvert(arguments[i - offset], element))
							return null;
						targets[i] = element;
					}
				}
				else
				{
					if (!CanConvert(source, type))
						return null;
					targets[index] = type;
				}
			}
			if (names.Count > 0 && Array.IndexOf(targets, null) >= 0)
				return null;
			return new ClrOverload(declaration, member, targets, extension, expanded, defaults, parameters);
		}

		// Exact saved signatures have already matched every parameter. Reuse
		// the ordinary tie breakers without conversions or params expansion.
		internal static ClrOverload Exact(MethodInfo method, Type[] signature, bool extension)
			=> new ClrOverload(method, method, signature, extension, false, false, method.GetParameters());

		internal static MemberInfo Select(List<ClrOverload> applicable, Type[] arguments, Type receiver)
		{
			foreach (var candidate in applicable)
			{
				if (applicable.All(other => candidate.Member == other.Member || candidate.BetterThan(other, arguments, receiver)))
					return candidate.Member;
			}
			var member = applicable[0].Member;
			throw new LuaEmitException(LuaEmitException.AmbiguousCall, member.DeclaringType, member.Name);
		}

		private bool BetterThan(ClrOverload other, Type[] arguments, Type receiver)
		{
			if (extension != other.extension)
				return !extension;
			// Only the most derived applicable declarations participate in the call.
			if (!extension && Member.DeclaringType != other.Member.DeclaringType &&
				(Member.DeclaringType.IsAssignableFrom(other.Member.DeclaringType) ||
				 other.Member.DeclaringType.IsAssignableFrom(Member.DeclaringType)))
				return other.Member.DeclaringType.IsAssignableFrom(Member.DeclaringType);

			var better = false;
			var identical = true;
			for (var i = 0; i < targets.Length; i++)
			{
				var left = targets[i];
				var right = other.targets[i];
				if (left == right)
					continue;
				identical = false;
				if (left.IsByRef || right.IsByRef)
					continue;
				var source = extension && i == 0 ? receiver : arguments[extension ? i - 1 : i];
				if (source == right || source != left && BetterTarget(right, left))
					return false;
				better |= source == left || BetterTarget(left, right);
			}
			if (!identical)
				return better;

			var generic = Member is MethodInfo { IsGenericMethod: true };
			if (generic != (other.Member is MethodInfo { IsGenericMethod: true }))
				return !generic;
			if (expanded != other.expanded)
				return !expanded;
			if (expanded && parameters.Length != other.parameters.Length)
				return parameters.Length > other.parameters.Length;
			if ((generic || declaration.DeclaringType.IsConstructedGenericType) && parameters.Length == other.parameters.Length)
			{
				var comparison = Specificity(DeclaredTypes(), other.DeclaredTypes());
				if (comparison != 0)
					return comparison > 0;
			}
			// When the conversions tie, prefer passing by value over an
			// implicit readonly borrow. Writable modifiers already match.
			if (parameters.Length == other.parameters.Length)
			{
				var preferValue = false;
				for (var i = 0; i < parameters.Length; i++)
				{
					if (parameters[i].ParameterType.IsByRef == other.parameters[i].ParameterType.IsByRef)
						continue;
					if (parameters[i].ParameterType.IsByRef)
						return false;
					preferValue = true;
				}
				if (preferValue)
					return true;
			}
			if (defaults != other.defaults)
				return !defaults;
			return expanded && BetterTarget(parameters[^1].ParameterType, other.parameters[^1].ParameterType);
		}

		private Type[] DeclaredTypes()
		{
			var type = declaration.DeclaringType;
			var original = type.IsConstructedGenericType
				? type.GetGenericTypeDefinition().GetMemberWithSameMetadataDefinitionAs(declaration)
				: declaration;
			// Explicit type arguments may have substituted T before ranking.
			// Compare the declarations so a concrete parameter still beats T.
			if (original is MethodInfo { IsConstructedGenericMethod: true } closed)
				original = closed.GetGenericMethodDefinition();
			var declared = original is MethodBase method ? method.GetParameters() : ((PropertyInfo)original).GetIndexParameters();
			// Adapted methods compete on their supplied inputs only.
			return declared.Take(parameters.Length).Select(p => p.ParameterType).ToArray();
		}

		private static int Specificity(Type[] left, Type[] right)
		{
			if (left.Length != right.Length)
				return 0;
			var result = 0;
			for (var i = 0; i < left.Length; i++)
			{
				var a = left[i];
				var b = right[i];
				while (a.IsByRef && b.IsByRef || a.IsArray && b.IsArray && a.GetArrayRank() == b.GetArrayRank())
				{
					a = a.GetElementType();
					b = b.GetElementType();
				}
				var comparison = a.IsConstructedGenericType && b.IsConstructedGenericType
					? Specificity(a.GenericTypeArguments, b.GenericTypeArguments)
					: b.IsGenericParameter.CompareTo(a.IsGenericParameter);
				if (comparison != 0 && result == -comparison)
					return 0;
				if (comparison != 0)
					result = comparison;
			}
			return result;
		}

		private static bool BetterTarget(Type left, Type right)
		{
			if (CanConvert(right, left))
				return false;
			if (CanConvert(left, right))
				return true;
			// For a string, C# prefers the span over other implicit conversions.
			// An identity conversion to string has already won in BetterThan.
			if (left == typeof(ReadOnlySpan<char>))
				return true;
			left = Nullable.GetUnderlyingType(left) ?? left;
			right = Nullable.GetUnderlyingType(right) ?? right;
			return (left == typeof(sbyte) || left == typeof(short) || left == typeof(int) || left == typeof(long)) &&
				(right == typeof(byte) || right == typeof(ushort) || right == typeof(uint) || right == typeof(ulong));
		}

		internal static bool IsStringSpanConversion(Type source, Type target)
			=> source == typeof(string) && target == typeof(ReadOnlySpan<char>);

		// Avoid Lua's automatic string, enum and numeric coercions here.
		internal static bool CanConvert(Type source, Type target)
		{
			if (source == target)
				return true;
			if (source == null)
				return !target.IsValueType || Nullable.GetUnderlyingType(target) != null;
			if (source.IsByRefLike || target.IsByRefLike)
				return IsStringSpanConversion(source, target);
			if (target.IsAssignableFrom(source))
			{
				// The CLR also allows, for example, int[] as uint[] or
				// IEnumerable<uint>. C# array covariance requires reference types.
				if (source.IsArray && (target.IsArray || target.IsConstructedGenericType))
				{
					var from = source.GetElementType();
					var to = target.IsArray ? target.GetElementType() : target.GenericTypeArguments[0];
					return from == to || !from.IsValueType && !to.IsValueType && CanConvert(from, to);
				}
				return true;
			}
			var underlying = Nullable.GetUnderlyingType(target);
			if (underlying != null)
				return CanConvert(Nullable.GetUnderlyingType(source) ?? source, underlying);
			if (Nullable.GetUnderlyingType(source) is Type value)
				return !target.IsValueType && target.IsAssignableFrom(value);
			if (source.IsEnum || target.IsEnum)
				return false;
			if (source.IsPrimitive && (target.IsPrimitive || target == typeof(decimal)))
				return WideningNumeric(source, target);
			return HasOperator(source) || HasOperator(target);

			bool HasOperator(Type type)
			{
				const BindingFlags flags = BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy;
				foreach (MethodInfo op in type.GetMember("op_Implicit", MemberTypes.Method, flags))
					if (op.IsSpecialName && op.ReturnType == target && op.GetParameters()[0].ParameterType == source)
						return true;
				return false;
			}
		}

		private static bool WideningNumeric(Type source, Type target)
		{
			var from = Type.GetTypeCode(source);
			var to = Type.GetTypeCode(target);
			if (from == TypeCode.Single)
				return to == TypeCode.Double;
			if (from == TypeCode.Char)
			{
				if (to == TypeCode.UInt16)
					return true;
				from = TypeCode.UInt16;
			}
			if (from < TypeCode.SByte || from > TypeCode.UInt64)
				return false;
			return to switch
			{
				TypeCode.Int16 => from is TypeCode.SByte or TypeCode.Byte,
				TypeCode.UInt16 => from == TypeCode.Byte,
				TypeCode.Int32 => from <= TypeCode.UInt16,
				TypeCode.UInt32 => from is TypeCode.Byte or TypeCode.UInt16,
				TypeCode.Int64 => from <= TypeCode.UInt32,
				TypeCode.UInt64 => from is TypeCode.Byte or TypeCode.UInt16 or TypeCode.UInt32,
				TypeCode.Single or TypeCode.Double or TypeCode.Decimal => true,
				_ => false
			};
		}
	}
}
