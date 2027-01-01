using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Dynamic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Neo.IronLua
{
	internal static class LuaDeconstruction
	{
		// Deconstruct is resolved against the actual item type and the calling Lua module.
		// Weak keys avoid retaining a module through its compiled readers.
		private delegate void Reader(object item, bool byValue, object[] slots);
		private delegate void BorrowReader(LuaBorrow item, object[] slots);

		private sealed class Readers
		{
			internal readonly ConditionalWeakTable<Type, ConcurrentDictionary<(int Count, bool Borrowed), Delegate>> ByType = new();
		}

		private static readonly object publicOnly = new();
		private static volatile ConditionalWeakTable<LuaExtensionRegistry, ConditionalWeakTable<object, Readers>> cache = new();

		// Only a shared registration can invalidate another runtime's readers.
		internal static void Invalidate(LuaExtensionRegistry extensions)
		{
			if (extensions == LuaType.SharedExtensions)
				cache = new();
			else
				cache.Remove(extensions);
		}

		internal static bool CanDeconstruct(Type type)
			=> type != typeof(string) && type != typeof(bool) && !LuaEmit.IsLuaNumber(type);

		// Keep the original symbol available to functions dumped before runtime-local registration.
		internal static LuaResult ExpandAssignment(object source, int count, Assembly module)
			=> ExpandAssignment(source, count, module, null);

		internal static LuaResult ExpandAssignment(object source, int count, Assembly module, LuaExtensionRegistry extensions)
		{
			if (source is ILuaValues { Count: not 1 })
				return source as LuaResult ?? LuaResult.FromValue(source);
			var item = source is ILuaValues values ? LuaResult.RawValues(values)[0] : source;
			if (item == null || !CanDeconstruct(item.GetType()) || FindReader(item.GetType(), count, module, extensions) is not Reader read)
				return source as LuaResult ?? LuaResult.FromValue(source);

			// A typed value was already boxed as a snapshot at the assignment site.
			// Preserve existing mutable boxes and never overwrite a borrowed list.
			var slots = new object[count];
			read(item, false, slots);
			return new LuaResult(LuaResult.CopyMode.None, slots);
		}

		// Retain the original slot when no reader applies. A native token
		// names a stack-only value and must never enter a result list.
		internal static LuaBorrow ExpandSlot(LuaBorrow source, int count, Assembly module, LuaExtensionRegistry extensions)
		{
			if (source.Tag is not LuaBorrow.Shape shape)
				return LuaBorrow.Value(ExpandAssignment(source.Tag, count, module, extensions));
			if (shape.Type.IsByRefLike || FindReader(shape.Type, count, module, extensions, shape) is not BorrowReader read)
				return source;
			var slots = new object[count];
			read(source, slots);
			return LuaBorrow.Value(new LuaResult(LuaResult.CopyMode.None, slots));
		}

		internal static LuaResult Unpack(object item, int count, Assembly module, Type elementType, ref LuaResult scratch, LuaExtensionRegistry extensions)
		{
			if (item == null)
				throw new LuaRuntimeException($"Cannot deconstruct nil into {count} values.", null);

			var type = item.GetType();
			var read = (Reader)FindReader(type, count, module, extensions) ?? throw MissingMethod(type, count);
			scratch ??= new LuaResult(LuaResult.CopyMode.None, new object[count]);
			read(item, elementType != null, LuaResult.RawValues(scratch));
			return scratch;
		}

		private static Delegate FindReader(Type type, int count, Assembly module, LuaExtensionRegistry extensions, LuaBorrow.Shape shape = null)
		{
			var modules = cache.GetOrAdd(extensions ?? LuaType.SharedExtensions, static _ => new());
			var readers = modules.GetOrAdd((object)module ?? publicOnly, static _ => new Readers());
			var arities = readers.ByType.GetOrAdd(type, static _ => new());
			return arities.GetOrAdd((count, shape != null), static (key, context) =>
				Bind(context.type, key.Count, context.module, context.extensions, context.shape), (type, module, extensions, shape));
		}

		private static Delegate Bind(Type type, int count, Assembly module, LuaExtensionRegistry extensions, LuaBorrow.Shape shape)
		{
			var item = Expression.Parameter(shape == null ? typeof(object) : typeof(LuaBorrow));
			Expression ReadValue() => shape == null ? Expression.Convert(item, type)
				: Expression.Call(typeof(LuaBorrow), nameof(LuaBorrow.Read), new[] { type }, item);
			var byValue = Expression.Parameter(typeof(bool));
			var slots = Expression.Parameter(typeof(object[]));
			Expression body;
			if (IsTuple(type))
			{
				if (!LuaMemberAccess.CanAccess(type, module))
					throw new LuaRuntimeException($"Cannot access tuple '{type.Name}'.", null);
				body = Fill(slots, TupleComponents(ReadValue(), count));
			}
			else
			{
				var method = Resolve(type, count, module, extensions);
				if (method == null)
					return null;
				var parameters = method.GetParameters();
				Expression input = item;
				if (shape == null && LuaStruct.IsStruct(type) && (method.IsStatic
					? LuaStruct.CanHoldBox(LuaType.ExtensionReceiver(parameters[0]))
					: !LuaEmit.IsReadOnly(type, method)))
					input = Expression.Condition(byValue, Expression.Call(typeof(LuaStruct), nameof(LuaStruct.Element), null,
						item, Expression.Constant(type, typeof(Type))), item);
				var outputs = parameters.Skip(method.IsStatic ? 1 : 0)
					.Select(p => Expression.Variable(p.ParameterType.GetElementType())).ToArray();
				Expression call;
				if (shape != null)
				{
					if (!method.IsStatic)
						call = LuaBorrowBinder.Access(type, method, shape, item, false, outputs, false);
					else if (LuaType.ExtensionReceiver(parameters[0]) == type)
						call = Expression.Call(method, outputs.Cast<Expression>().Prepend(ReadValue()));
					else
						throw new LuaRuntimeException(LuaBorrow.Escape, null);
				}
				else if (method.IsStatic)
				{
					var target = LuaType.ExtensionReceiver(parameters[0]);
					Expression receiver = Expression.Convert(item, target);
					if (LuaStruct.CanHoldBox(target) && LuaStruct.IsStruct(type))
						receiver = Expression.Convert(Expression.Call(typeof(LuaEmit), nameof(LuaEmit.CheckObject), null,
							input, Expression.Constant(null, typeof(Delegate))), target);
					call = Expression.Call(method, outputs.Cast<Expression>().Prepend(receiver));
				}
				else
				{
					if (input != item)
						input = Expression.Call(typeof(LuaEmit), nameof(LuaEmit.CheckReceiver), null,
							input, Expression.Constant(method, typeof(MemberInfo)), Expression.Constant(false));
					Expression receiver = type.IsValueType
						? Expression.Unbox(input, type)
						: Expression.Convert(item, method.DeclaringType);
					call = Expression.Call(receiver, method, outputs);
				}
				body = Expression.Block(outputs, call, Fill(slots, outputs));
			}
			return shape == null
				? Expression.Lambda<Reader>(body, item, byValue, slots).Compile()
				: Expression.Lambda<BorrowReader>(body, item, slots).Compile();
		}

		internal static bool IsTuple(Type type)
			=> type.Assembly == typeof(ValueTuple).Assembly && typeof(ITuple).IsAssignableFrom(type);

		internal static List<Expression> TupleComponents(Expression tuple, int count)
		{
			var components = new List<Expression>();
			// Only Rest extends the outer tuple. An ItemN that is a tuple stays intact.
			while (true)
			{
				var length = tuple.Type.GetGenericArguments().Length;
				for (var i = 1; i <= Math.Min(7, length); i++)
					components.Add(Expression.PropertyOrField(tuple, "Item" + i));
				if (length != 8)
					break;
				tuple = Expression.PropertyOrField(tuple, "Rest");
				if (!IsTuple(tuple.Type))
					throw new LuaRuntimeException("Invalid tuple continuation.", null);
			}
			if (components.Count != count)
				throw new LuaRuntimeException($"Cannot deconstruct a tuple of {components.Count} values into {count} variables.", null);
			return components;
		}

		private static Expression Fill(Expression slots, IEnumerable<Expression> components)
			=> Expression.Block(components.Select((value, i) => Expression.Assign(
				Expression.ArrayAccess(slots, Expression.Constant(i)), Lua.EnsureType(value, typeof(object)))));

		internal static LuaRuntimeException MissingMethod(Type type, int count)
			=> new LuaRuntimeException($"Cannot deconstruct '{type.Name}' into {count} values. Expected an accessible Deconstruct method with {count} out parameters.", null);

		internal static MethodInfo Resolve(Type type, int count, LuaMemberAccess module, LuaExtensionRegistry extensions)
		{
			var candidates = new List<ClrOverload>();
			var otherArity = false;
			foreach (var member in LuaType.GetType(type).EnumerateMembers<MethodInfo>(LuaMethodEnumerate.Dynamic, "Deconstruct", false, module, extensions))
			{
				var offset = member.IsStatic ? 1 : 0;
				if (member.ReturnType != typeof(void) || member.GetParameters().Length <= offset)
					continue;
				var method = member.IsGenericMethodDefinition && member.IsStatic
					? LuaEmit.CloseMethod(member, new CallInfo(0), Type.EmptyTypes, type)
					: member;
				if (method == null || method.ContainsGenericParameters)
					continue;
				var parameters = method.GetParameters();
				// Stack-only receivers cannot be converted to object or an interface.
				var receiver = method.IsStatic ? LuaType.ExtensionReceiver(parameters[0]) : null;
				if (method.IsStatic && (type.IsByRefLike ? receiver != type : !receiver.IsAssignableFrom(type)))
					continue;
				if (parameters.Skip(offset).Any(p => !p.IsOut || p.IsIn || !p.ParameterType.IsByRef ||
					p.ParameterType.GetElementType() is { IsPointer: true } or { IsFunctionPointer: true }
					|| !type.IsByRefLike && p.ParameterType.GetElementType().IsByRefLike))
					continue;
				if (parameters.Length != count + offset)
				{
					otherArity = true;
					continue;
				}
				var signature = parameters.Select(p => p.ParameterType).ToArray();
				if (method.IsStatic)
					signature[0] = receiver;
				candidates.Add(ClrOverload.Exact(method, signature, method.IsStatic));
			}
			if (candidates.Count == 0)
				return otherArity ? throw MissingMethod(type, count) : null;
			try
			{
				return (MethodInfo)ClrOverload.Select(candidates, Type.EmptyTypes, type);
			}
			catch (LuaEmitException e)
			{
				throw new LuaRuntimeException(e.Message, e);
			}
		}
	}
}
