using System;
using System.Dynamic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace Neo.IronLua
{
	// A site chooses a plan from ordinary DLR operands. The plan is invoked
	// synchronously with stack slots. Null means use the original Lua site,
	// including all custom meta-object dispatch and normal overload rules.
	internal sealed class LuaBorrowBinder : DynamicMetaObjectBinder
	{
		private readonly Lua lua;
		private readonly CallSiteBinder operation;
		private readonly Type[] operandTypes;
		private readonly Type[] annotations;
		private readonly int?[] aliases;
		private readonly Type planType;

		internal LuaBorrowBinder(Lua lua, CallSiteBinder operation, Type[] operandTypes, Type[] annotations, int?[] aliases)
		{
			this.lua = lua;
			this.operation = operation;
			this.operandTypes = operandTypes;
			this.annotations = annotations;
			this.aliases = aliases;
			planType = Expression.GetDelegateType(Enumerable.Repeat(typeof(LuaBorrow), operandTypes.Length + 1).ToArray());
		}

		public override Type ReturnType => planType;

		public override DynamicMetaObject Bind(DynamicMetaObject target, DynamicMetaObject[] args)
		{
			var identity = args[^1];
			var inputs = args[..^1];
			var all = inputs.Prepend(target).ToArray();
			var guard = Lua.GetMethodSignatureRestriction(target, inputs, matchResults: true)
				.Merge(BindingRestrictions.GetInstanceRestriction(identity.Expression, identity.Value));
			foreach (var input in all)
				if (input.Value is LuaBorrow.Shape)
					guard = guard.Merge(BindingRestrictions.GetInstanceRestriction(input.Expression, input.Value));

			// A different callable at a warmed site must never inherit the
			// privileges of a built-in that can consume an unboxed location.
			if (operation is InvokeBinder && all.Any(i => i.Value is LuaBorrow.Shape))
				guard = guard.Merge(BindingRestrictions.GetInstanceRestriction(target.Expression, target.Value));

			var parameters = all.Select(_ => Expression.Parameter(typeof(LuaBorrow))).ToArray();
			Expression body;
			try
			{
				body = Plan(all, parameters, (Assembly)identity.Value);
			}
			catch (LuaEmitException e)
			{
				body = Error(e.Message);
			}
			if (body == null && all.Any(i => i.Value is LuaBorrow.Shape))
				body = Error(LuaBorrow.Escape);

			var plan = body == null ? null : Expression.Lambda(planType, body, parameters).Compile();
			return new DynamicMetaObject(Expression.Constant(plan, planType), guard);
		}

		private static Expression Error(string message)
			=> Lua.ThrowExpression(message, typeof(LuaBorrow));

		private static Expression Value(Expression value)
			=> value.Type == typeof(LuaBorrow) ? value
				: Expression.Call(typeof(LuaBorrow), nameof(LuaBorrow.Value), null, Lua.EnsureType(value, typeof(object)));

		private static Expression Object(Expression slot)
			=> Expression.Call(typeof(LuaBorrow), nameof(LuaBorrow.Object), null, slot);

		private static Expression Read(Expression slot, Type type)
			=> Expression.Call(typeof(LuaBorrow), nameof(LuaBorrow.Read), new[] { type }, slot);

		private static Expression Immutable(MemberInfo member)
			=> Error($"Member '{member.Name}' is not writable on an immutable value.");

		private static Type Actual(DynamicMetaObject input)
			=> input.Value is LuaBorrow.Shape s ? s.Type : input.LimitType;

		private Expression Plan(DynamicMetaObject[] all, ParameterExpression[] slots, LuaMemberAccess module)
		{
			var target = all[0];
			var receiver = target.Value as LuaBorrow.Shape;
			var scoped = all.Any(i => i.Value is LuaBorrow.Shape);
			var type = receiver == null && !LuaEmit.IsDynamicType(operandTypes[0]) ? operandTypes[0] : Actual(target);
			var writing = operation is SetIndexBinder or SetMemberBinder;
			var args = all[1..(writing ? all.Length - 1 : all.Length)];
			if (operation is InvokeBinder)
			{
				if (!scoped)
					return null;
				var method = target.Value switch
				{
					LuaMethod m => m.Method,
					Delegate callback when callback.GetInvocationList().Length == 1 => callback.Method,
					_ => null
				};
				if (method == typeof(LuaGlobal).GetMethod("LuaClone", BindingFlags.NonPublic | BindingFlags.Static)
					&& args.Length == 1 && args[0].Value is LuaBorrow.Shape source)
					return Value(Expression.Convert(Read(slots[1], source.Type), typeof(object)));
				if (method == typeof(LuaGlobal).GetMethod(nameof(LuaGlobal.LuaRawEqual)) && args.Length == 2)
					return Value(Expression.Call(typeof(LuaBorrow), nameof(LuaBorrow.Same), null, slots[1], slots[2]));
				// Only an actual CLR delegate with by-reference parameters
				// can consume a borrowed input without Lua object transport.
				if (target.Value is not Delegate d || !d.GetType().GetMethod("Invoke").GetParameters().Any(p => p.ParameterType.IsByRef))
					return null;
			}
			if (target.Value == null || target.Value is IDynamicMetaObjectProvider || type.IsPrimitive || type == typeof(string))
				return null;

			Expression ConvertArgument(int index, Type destination, MemberInfo boundary = null)
			{
				if (all[index].Value is LuaBorrow.Shape input)
				{
					if (!destination.IsValueType || destination.IsByRefLike)
						return Lua.ThrowExpression(LuaBorrow.Escape, destination);
					return LuaEmit.ConvertWithRuntime(lua, Read(slots[index], input.Type), input.Type, destination, module);
				}
				var value = LuaEmit.ConvertWithRuntime(lua, Object(slots[index]), Actual(all[index]), destination, module);
				return LuaEmit.GuardArgument(value, boundary);
			}

			if (operation is GetIndexBinder or SetIndexBinder && type.IsArray)
			{
				var element = type.GetElementType();
				if (!LuaStruct.IsStruct(element) || args.Length != type.GetArrayRank())
					return null;
				var indexes = args.Select((a, i) => ConvertArgument(i + 1, typeof(int)));
				var array = Expression.Convert(Object(slots[0]), type);
				var cell = Expression.ArrayAccess(array, indexes);
				return writing
					? Value(Expression.Block(Expression.Assign(cell, ConvertArgument(slots.Length - 1, element)), Expression.Empty()))
					: Expression.Call(typeof(LuaBorrow), nameof(LuaBorrow.Location), new[] { element }, cell, Expression.Constant(true));
			}

			MemberInfo member;
			var owner = LuaType.GetType(type);
			var mode = type == operandTypes[0] ? LuaMethodEnumerate.Typed : LuaMethodEnumerate.Dynamic;
			if (operation is InvokeBinder)
				member = type.GetMethod("Invoke");
			else if (operation is GetIndexBinder or SetIndexBinder)
			{
				var properties = type.GetRuntimeProperties().Where(p => p.GetIndexParameters().Length != 0
					&& !(p.GetMethod ?? p.SetMethod).IsStatic && LuaMemberAccess.CanAccess(p, module)).ToArray();
				if (!scoped && !properties.Any(p => p.PropertyType.IsByRef))
					return null;
				member = LuaEmit.FindMember(properties, new CallInfo(args.Length), args, Actual, false);
			}
			else if (operation is InvokeMemberBinder call)
			{
				var candidates = owner.EnumerateMembers<MethodInfo>(mode, call.Name, call.IgnoreCase, module).ToArray();
				if (!scoped && !candidates.Any(m => m.ReturnType.IsByRef))
					return null;
				if (annotations?.Any(a => a != null && !LuaMemberAccess.CanAccess(a, module)) == true)
					return Error("Inaccessible argument type.");
				var refs = new LuaReference[args.Length];
				for (int i = 0; i < args.Length; i++)
					if (operandTypes[i + 1] == typeof(LuaReference))
						refs[i] = args[i].Value is LuaBorrow.Shape shape
							? new LuaReference(null, shape.Type, true) : args[i].Value as LuaReference;
				var types = args.Select((a, i) => refs[i] == null ? LuaEmit.ClrArgumentType(a.Value) : typeof(LuaReference)).ToArray();
				for (var i = 0; i < args.Length; i++)
					if (refs[i] == null && args[i].Value is LuaBorrow.Shape shape)
						types[i] = shape.Type;
				member = LuaEmit.FindMember(candidates, call.CallInfo, types, t => t, true, type, refs, annotations);
			}
			else
			{
				var name = operation is GetMemberBinder get ? get.Name : ((SetMemberBinder)operation).Name;
				member = owner.EnumerateMembers<MemberInfo>(mode, name, false, module).FirstOrDefault();
			}

			if (member == null)
				return null;
			if (member is FieldInfo field)
			{
				if (field.IsStatic || field.FieldType.IsByRef || field.FieldType.IsByRefLike)
					return null;
				var location = !field.IsInitOnly && LuaStruct.IsStruct(field.FieldType);
				if (!scoped && (writing || !location))
					return null;
				if (writing && field.IsInitOnly)
					return Immutable(field);
				if (receiver == null && type.IsValueType)
				{
					// A nested field on a pre-existing mutable box is addressable.
					// The same runtime type can also be a by-value snapshot.
					var box = Object(slots[0]);
					var snapshot = Expression.Call(typeof(LuaStruct), nameof(LuaStruct.IsSnapshot), null, box);
					if (writing)
						return Expression.Condition(snapshot, Immutable(field), Access(type, member, null, slots[0], true,
							new[] { ConvertArgument(slots.Length - 1, field.FieldType, field) }, true));
					return Expression.Condition(snapshot, Value(Expression.Field(Expression.Unbox(box, type), field)),
						Access(type, member, null, slots[0], false, Array.Empty<Expression>(), true));
				}
				return Access(type, member, receiver, slots[0], writing,
					writing ? new[] { ConvertArgument(slots.Length - 1, field.FieldType, field) } : Array.Empty<Expression>(), location);
			}

			MethodInfo accessor;
			if (member is PropertyInfo property)
			{
				if (!scoped && !property.PropertyType.IsByRef)
					return null;
				accessor = writing && !property.PropertyType.IsByRef ? property.SetMethod : property.GetMethod;
				if (!LuaMemberAccess.CanAccess(accessor, module) || LuaEmit.IsInitOnlySetter(accessor))
					return writing ? Immutable(property) : null;
			}
			else if (member is MethodInfo method && operation is InvokeMemberBinder or InvokeBinder)
			{
				if (!scoped && !method.ReturnType.IsByRef)
					return null;
				accessor = method;
			}
			else
				return null;

			if (accessor.IsStatic || accessor.ContainsGenericParameters || accessor.ReturnType.IsByRefLike || LuaEmit.IsInitOnlySetter(accessor))
				return null;

			var result = accessor.ReturnType;
			var byRef = result.IsByRef;
			bool readOnly = byRef && (accessor.ReturnParameter.IsIn
				|| accessor.ReturnParameter.IsDefined(typeof(IsReadOnlyAttribute), false)
				|| accessor.ReturnParameter.GetRequiredCustomModifiers().Length != 0);
			if (writing && (readOnly || byRef && receiver?.Writable == false))
				return Immutable(accessor);
			var signature = accessor.GetParameters();
			if (byRef && (result.GetElementType().IsByRefLike || signature.Any(p => p.ParameterType.IsByRef || p.ParameterType.IsByRefLike)))
				return Error("Cannot retain a scoped borrow from this signature.");
			var replace = writing && byRef;
			if (signature.Length != slots.Length - (replace ? 2 : 1))
				return null;
			if (writing && !replace)
				args = all[1..];
			var supplied = new DynamicMetaObject[args.Length];
			for (var i = 0; i < args.Length; i++)
			{
				var slot = slots[i + 1];
				Expression input = args[i].Value is LuaBorrow.Shape ? slot : Object(slot);
				supplied[i] = new DynamicMetaObject(input, BindingRestrictions.Empty, args[i].Value);
				if (annotations?[i] is Type annotation)
					supplied[i] = new LuaModuleBinder.LocalInput(supplied[i], null, annotation);
			}
			if (aliases != null)
				for (int i = 0; i < supplied.Length; i++)
					if (aliases[i] is int index)
						supplied[i] = new LuaModuleBinder.LocalInput(supplied[i], supplied[index], annotations?[i]);

			Type InputType(DynamicMetaObject item)
				=> operandTypes[Array.IndexOf(supplied, item) + 1] == typeof(LuaReference)
					? typeof(LuaReference) : Actual(item);

			Expression Invoke(Expression[] arguments)
			{
				if (replace)
				{
					// Acquire a writable destination before reading the current
					// contents of a live source. Its getter can change that source.
					var element = result.GetElementType();
					var source = ConvertArgument(slots.Length - 1, element, accessor);
					if (LuaStruct.IsStruct(element))
					{
						var destination = Access(type, accessor, receiver, slots[0], false, arguments, true);
						return Value(Expression.Call(typeof(LuaBorrow), nameof(LuaBorrow.Replace), new[] { element }, destination, source));
					}
					arguments = arguments.Append(source).ToArray();
				}
				if (member is PropertyInfo && !writing && !byRef && receiver?.Writable == false
					&& !LuaEmit.IsReadOnly(type, accessor))
					return Value(Expression.Call(Read(slots[0], type), accessor, arguments));
				return Access(type, accessor, receiver, slots[0], replace, arguments, !readOnly);
			}

			var info = operation switch
			{
				InvokeMemberBinder invocation => invocation.CallInfo,
				InvokeBinder invocation => invocation.CallInfo,
				_ => new CallInfo(signature.Length)
			};
			var callBody = Value(LuaEmit.BindParameter(lua, Invoke, signature, info, supplied,
				item => item.Expression, InputType, false, module: module));
			// A snapshot can share a DLR rule with an existing box. Check the
			// actual receiver before exposing a mutable address to a method.
			if (receiver == null && type.IsValueType && (!LuaEmit.IsReadOnly(type, accessor) || byRef && !readOnly))
				return Expression.Condition(Expression.Call(typeof(LuaStruct), nameof(LuaStruct.IsSnapshot), null,
					Object(slots[0])), Immutable(accessor), callBody);
			return callBody;
		}

		// Expression trees cannot pass a T& result to a ref T parameter, or
		// use it as an addressable receiver. Keep this bridge small: operands
		// have already been evaluated and converted, in source order.
		private static Expression Access(Type type, MemberInfo member, LuaBorrow.Shape receiver, Expression target,
			bool replace, Expression[] arguments, bool writable)
		{
			var method = member as MethodInfo;
			var field = member as FieldInfo;
			var result = method?.ReturnType ?? field.FieldType;
			var address = !replace && (result.IsByRef || field != null && writable);
			var element = result.IsByRef ? result.GetElementType() : result;
			if (element.IsPointer || element.IsFunctionPointer || element.IsByRefLike || element.IsByRef)
				return Error("Unsupported scoped reference result.");
			var location = address && LuaStruct.IsStruct(element);
			var output = replace ? typeof(void) : location ? typeof(LuaBorrow) : element;
			var operands = arguments.Prepend(target).ToArray();
			var inputs = operands.Select(a => a.Type).ToArray();
			var signature = method?.GetParameters();
			if (signature != null)
				for (var i = 0; i < signature.Length; i++)
					if (signature[i].ParameterType.IsByRef && inputs[i + 1] != typeof(LuaBorrow))
						inputs[i + 1] = signature[i].ParameterType;
			var bridge = new DynamicMethod("LuaAccess", output, inputs, typeof(LuaBorrow));
			var il = bridge.GetILGenerator();

			void LoadAddress(Type t, bool write)
			{
				il.Emit(write ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
				il.Emit(OpCodes.Call, typeof(LuaBorrow).GetMethod(nameof(LuaBorrow.Address),
					BindingFlags.Static | BindingFlags.NonPublic).MakeGenericMethod(t));
			}

			il.Emit(OpCodes.Ldarg_0);
			if (receiver != null)
				LoadAddress(type, method != null ? !LuaEmit.IsReadOnly(type, method) : replace);
			else
			{
				il.Emit(OpCodes.Call, typeof(LuaBorrow).GetMethod(nameof(LuaBorrow.Object), BindingFlags.Static | BindingFlags.NonPublic));
				il.Emit(type.IsValueType ? OpCodes.Unbox : OpCodes.Castclass, type);
			}

			if (method != null)
			{
				for (short i = 0; i < signature.Length; i++)
				{
					il.Emit(OpCodes.Ldarg, (short)(i + 1));
					if (signature[i].ParameterType.IsByRef && inputs[i + 1] == typeof(LuaBorrow))
						LoadAddress(signature[i].ParameterType.GetElementType(), LuaEmit.RequiresReference(signature[i]));
				}
				if (type.IsValueType && method.DeclaringType != type)
					il.Emit(OpCodes.Constrained, type);
				il.Emit(type.IsValueType && method.DeclaringType == type ? OpCodes.Call : OpCodes.Callvirt, method);
				if (replace)
				{
					il.Emit(OpCodes.Ldarg, (short)arguments.Length);
					il.Emit(OpCodes.Stobj, element);
				}
			}
			else if (replace)
			{
				il.Emit(OpCodes.Ldarg_1);
				il.Emit(OpCodes.Stfld, field);
			}
			else
				il.Emit(location ? OpCodes.Ldflda : OpCodes.Ldfld, field);

			if (location)
			{
				il.Emit(writable && receiver?.Writable != false ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
				il.Emit(OpCodes.Call, typeof(LuaBorrow).GetMethod(nameof(LuaBorrow.Location),
					BindingFlags.Static | BindingFlags.NonPublic).MakeGenericMethod(element));
			}
			else if (address && result.IsByRef)
				il.Emit(OpCodes.Ldobj, element);
			il.Emit(OpCodes.Ret);
			return Value(Expression.Call(bridge, operands));
		}
	}
}
