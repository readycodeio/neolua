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
		internal readonly Type PlanType;
		private readonly LuaBorrow.Shape[] views;
		private readonly Parser.ViewContinuation continuation;

		internal LuaBorrowBinder(Lua lua, CallSiteBinder operation, Type[] operandTypes, Type[] annotations, int?[] aliases,
			LuaBorrow.Shape[] views, Parser.ViewContinuation continuation)
		{
			this.lua = lua;
			this.operation = operation;
			this.operandTypes = operandTypes;
			this.annotations = annotations;
			this.aliases = aliases;
			this.views = views;
			this.continuation = continuation;
			PlanType = Expression.GetDelegateType(Enumerable.Repeat(typeof(LuaBorrow), operandTypes.Length)
				.Concat(views.Select(v => v.Type)).Append(typeof(LuaBorrow)).ToArray());
		}

		public override Type ReturnType => continuation == null ? PlanType : typeof(object);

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
			var native = views.Select(v => Expression.Parameter(v.Type)).ToArray();
			var signature = parameters.Concat(native).ToArray();
			Expression body;
			try
			{
				if (operation is InvokeBinder invoke && invoke.CallInfo.ArgumentNames.Count == 0 && annotations == null
					&& inputs.Length is 2 or 3 && inputs[0].Value is LuaTable && (inputs.Length == 2 || inputs[1].Value is not LuaBorrow.Shape)
					&& inputs[^1].Value is LuaBorrow.Shape item && !operandTypes.Contains(typeof(LuaReference))
					&& LuaGlobal.TableWriter(target.Value, inputs.Length) is Delegate writer)
				{
					var position = Array.IndexOf(views, item);
					var value = position < 0 ? Expression.Call(typeof(LuaBorrow), nameof(LuaBorrow.Export), null, parameters[^1])
						: Parser.ExportValue(native[position], false, Parser.BoxTarget.TableValue);
					var table = Expression.Convert(Object(parameters[1]), typeof(LuaTable));
					var call = inputs.Length == 2 ? Expression.Call(writer.Method, table, value)
						: Expression.Call(writer.Method, table, Object(parameters[2]), value);
					body = Value(call.Type == typeof(void) ? Expression.Block(call, Expression.Property(null, Lua.ResultEmptyPropertyInfo)) : call);
				}
				else
					body = all.Any(a => a.Value is LuaBorrow.Shape shape && shape.Type.IsByRefLike)
						? Native(all, parameters, native, (Assembly)identity.Value)
						: Plan(all, parameters, (Assembly)identity.Value);
			}
			catch (LuaEmitException e)
			{
				body = Error(e.Message);
			}
			if (body == null && all.Any(i => i.Value is LuaBorrow.Shape))
				body = Error(LuaBorrow.Escape);

			object plan;
			if (body?.Type.IsByRefLike == true && body.Type != typeof(LuaBorrow))
				plan = continuation?.Compile(body, signature);
			else
				plan = body == null ? null : Expression.Lambda(PlanType, body, signature).Compile();
			return new DynamicMetaObject(Expression.Constant(plan, ReturnType), guard);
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

		// The DLR only saw opaque, per-binding tokens. The selected delegate
		// is called immediately with the corresponding real typed arguments.
		private Expression Native(DynamicMetaObject[] all, ParameterExpression[] slots, ParameterExpression[] native, LuaMemberAccess module)
		{
			var inputs = new DynamicMetaObject[all.Length];
			for (int i = 0; i < all.Length; i++)
			{
				if (all[i].Value is LuaBorrow.Shape token)
				{
					if (!token.Type.IsByRefLike)
					{
						if (i == 0 || operandTypes[i] == typeof(LuaReference))
							return Error("Cannot pass a scoped view through this managed reference signature.");
						inputs[i] = new DynamicMetaObject(slots[i], BindingRestrictions.Empty, token);
						continue;
					}
					var position = Array.IndexOf(views, token);
					if (position < 0 || operandTypes[i] == typeof(LuaReference))
						return Error("Cannot pass or retain a scoped view outside its binding.");
					inputs[i] = new DynamicMetaObject(native[position], BindingRestrictions.Empty, token);
				}
				else
					inputs[i] = new DynamicMetaObject(Object(slots[i]), BindingRestrictions.Empty, all[i].Value);
			}
			var target = inputs[0];
			var type = Actual(target);
			var arguments = inputs[1..];
			if (LuaModuleBinder.MapInputs(arguments, annotations, aliases, module) is Type denied)
				return Error($"Argument type '{denied}' is inaccessible.");
			if (!type.IsByRefLike && (all[0].Value == null || all[0].Value is IDynamicMetaObjectProvider || type.IsValueType))
				return Error("Cannot pass a scoped view through an object.");
			Expression body;
			if (operation is InvokeBinder invoke && target.Value is Delegate)
			{
				var callable = Expression.Convert(target.Expression, type);
				var method = type.GetMethod("Invoke");
				body = LuaEmit.BindParameter(lua, args => Expression.Invoke(callable, args), method.GetParameters(),
					invoke.CallInfo, arguments, item => item.Expression, Actual, false, callable, module);
			}
			else if (operation is InvokeMemberBinder call)
			{
				if (!LuaEmit.TryInvokeMember(lua, LuaType.GetType(type), target, call.CallInfo, arguments,
					call.Name, call.IgnoreCase, e => e.Expression, Actual, false, out body, module))
					return Error("A scoped view requires a matching typed parameter.");
			}
			else if (!type.IsByRefLike)
				return Error("Cannot pass or store a scoped view through an object.");
			else if (operation is GetMemberBinder get)
			{
				if (LuaEmit.TryGetMember(target.Expression, type, get.Name, get.IgnoreCase, out body, module,
					(get as Lua.LuaGetMemberBinder)?.ReadMode ?? LuaMemberRead.Callable, lua) != LuaTryGetMemberReturn.ValidExpression)
					return Error($"Cannot read member '{get.Name}' of a scoped view.");
			}
			else if (operation is SetMemberBinder set)
			{
				if (LuaEmit.TrySetMember(target.Expression, type, set.Name, set.IgnoreCase, t =>
					LuaEmit.ConvertWithRuntime(lua, arguments[0].Expression, Actual(arguments[0]), t, module), out body, module)
					!= LuaTrySetMemberReturn.ValidExpression)
					return Error($"Member '{set.Name}' is not writable on a scoped view.");
			}
			else if (operation is GetIndexBinder)
				body = LuaEmit.GetIndex(lua, target, arguments, e => e.Expression, Actual, false, module);
			else if (operation is SetIndexBinder)
				body = LuaEmit.SetIndex(lua, target, arguments[..^1], arguments[^1], e => e.Expression, Actual, false, module);
			else
				return Error("Cannot pass a scoped view through an object.");
			if (body.Type.IsByRef)
				return Error("Cannot retain a reference from a scoped view.");
			body = Parser.ProtectView(body);
			return body.Type.IsByRefLike ? body : Value(body);
		}

		private static bool ReturnsScopedResult(MethodInfo method)
			=> method.ReturnType.IsByRef || method.ReturnType.IsByRefLike;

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
				var factory = target.Value is Delegate candidate && candidate.GetType().GetMethod("Invoke").ReturnType.IsByRefLike;
				if (!scoped && !factory)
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
				if (!factory && (target.Value is not Delegate d || !d.GetType().GetMethod("Invoke").GetParameters().Any(p => p.ParameterType.IsByRef)))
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

			var singleResult = false;
			var outputs = 0;
			MemberInfo member;
			var owner = LuaType.GetType(type);
			var mode = type == operandTypes[0] ? LuaMethodEnumerate.Typed : LuaMethodEnumerate.Dynamic;
			if (operation is InvokeBinder invoke)
			{
				var invokeMethod = type.GetMethod("Invoke");
				var parameters = invokeMethod.GetParameters();
				member = parameters.Length > 0 && LuaEmit.PureOut(parameters[^1])
					? Resolve(new[] { invokeMethod }, invoke.CallInfo) : invokeMethod;
			}
			else if (operation is GetIndexBinder or SetIndexBinder)
			{
				var properties = type.GetRuntimeProperties().Where(p => p.GetIndexParameters().Length != 0
					&& !(p.GetMethod ?? p.SetMethod).IsStatic && LuaMemberAccess.CanAccess(p, module)).ToArray();
				if (!scoped && !properties.Any(p => p.PropertyType.IsByRef || p.PropertyType.IsByRefLike))
					return null;
				member = LuaEmit.FindMember(properties, new CallInfo(args.Length), args, Actual, false);
			}
			else if (operation is InvokeMemberBinder call)
			{
				var candidates = owner.EnumerateMembers<MethodInfo>(mode, call.Name, call.IgnoreCase, module, lua.Extensions).ToArray();
				if (!scoped && !candidates.Any(ReturnsScopedResult))
					return null;
				if (annotations?.Any(a => a != null && !LuaMemberAccess.CanAccess(a, module)) == true)
					return Error("Inaccessible argument type.");
				member = Resolve(candidates, call.CallInfo);
			}
			else
			{
				var name = operation is GetMemberBinder get ? get.Name : ((SetMemberBinder)operation).Name;
				using var members = owner.EnumerateMembers<MemberInfo>(mode, name, false, module, lua.Extensions).GetEnumerator();
				member = members.MoveNext() ? members.Current : null;
				if (member is MethodInfo)
				{
					if (operation is not Lua.LuaGetMemberBinder { ReadMode: not LuaMemberRead.Callable } read)
						return null;
					// Ordinary reads stay on the original Lua site unless an overload
					// can produce a managed reference or stack-only view.
					if (!scoped)
					{
						while (members.Current is not MethodInfo candidate || !ReturnsScopedResult(candidate))
							if (!members.MoveNext())
								return null;
					}
					var candidates = owner.EnumerateMembers<MethodInfo>(mode, name, read.IgnoreCase, module, lua.Extensions).ToArray();
					// As in LuaEmit.TryGetMember, brackets select generic overloads before indexing a result.
					if (read.ReadMode is LuaMemberRead.Indexed or LuaMemberRead.IndexedCall && candidates.Any(m => m.IsGenericMethodDefinition))
						return null;
					member = LuaEmit.PropertyMethod(candidates, type);
					singleResult = read.ReadMode != LuaMemberRead.Value;
				}
			}

			MethodInfo Resolve(MethodInfo[] candidates, CallInfo callInfo)
			{
				var refs = new LuaReference[args.Length];
				for (int i = 0; i < args.Length; i++)
					if (operandTypes[i + 1] == typeof(LuaReference))
						refs[i] = args[i].Value is LuaBorrow.Shape shape
							? new LuaReference(null, shape.Type, true) : args[i].Value as LuaReference;
				// Keep the final result list intact until FindCall expands it.
				// Bind already guards the element types and count at this site.
				Type ArgumentType(DynamicMetaObject item)
					=> refs[Array.IndexOf(args, item)] != null ? typeof(LuaReference) : Actual(item);
				return LuaEmit.FindCall(candidates, callInfo, args, ArgumentType, true, type, out outputs, refs, annotations);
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
				if (!scoped && !property.PropertyType.IsByRef && (writing || !property.PropertyType.IsByRefLike))
					return null;
				accessor = writing && !property.PropertyType.IsByRef ? property.SetMethod : property.GetMethod;
				if (!LuaMemberAccess.CanAccess(accessor, module) || LuaEmit.IsInitOnlySetter(accessor))
					return writing ? Immutable(property) : null;
			}
			else if (member is MethodInfo method)
			{
				if (!scoped && !ReturnsScopedResult(method))
					return null;
				accessor = method;
			}
			else
				return null;

			if (accessor.IsStatic || accessor.ContainsGenericParameters || LuaEmit.IsInitOnlySetter(accessor))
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
			if (result.IsByRefLike && (continuation == null || signature.Any(p => p.ParameterType.IsByRef)))
				return null;
			if (!result.IsByRefLike && outputs == 0 && signature.Length != slots.Length - (replace ? 2 : 1))
				return null;
			if (writing && !replace)
				args = all[1..];
			var supplied = new DynamicMetaObject[args.Length];
			for (var i = 0; i < args.Length; i++)
			{
				var slot = slots[i + 1];
				Expression input = args[i].Value is LuaBorrow.Shape ? slot : Object(slot);
				supplied[i] = new DynamicMetaObject(input, BindingRestrictions.Empty, args[i].Value);
			}
			if (LuaModuleBinder.MapInputs(supplied, annotations, aliases, module) is Type denied)
				return Error($"Argument type '{denied}' is inaccessible.");

			Type InputType(DynamicMetaObject item)
				=> operandTypes[Array.IndexOf(supplied, item) + 1] == typeof(LuaReference)
					? typeof(LuaReference) : Actual(item);

			Expression Invoke(Expression[] arguments)
			{
				if (result.IsByRefLike)
				{
					if (receiver != null)
						return Access(type, accessor, receiver, slots[0], false, arguments, false);
					var instance = Object(slots[0]);
					if (type.IsValueType)
						instance = Expression.Call(typeof(LuaEmit), nameof(LuaEmit.CheckReceiver), null, instance,
							Expression.Constant(accessor, typeof(MemberInfo)), Expression.Constant(member is PropertyInfo));
					return Expression.Call(type.IsValueType ? Expression.Unbox(instance, type)
						: Expression.Convert(instance, type), accessor, arguments);
				}
				if (replace)
				{
					// Acquire a writable destination before reading the current
					// contents of a live source. Its getter can change that source.
					var element = result.GetElementType();
					var source = ConvertArgument(slots.Length - 1, element, accessor);
					if (LuaStruct.IsStruct(element))
					{
						var destination = Access(type, accessor, receiver, slots[0], false, arguments, true);
						var views = new Parser.TemporaryViews();
						var store = Expression.Call(typeof(LuaBorrow), nameof(LuaBorrow.Replace), new[] { element },
							views.Track(destination), source);
						return Value(views.Guard(store));
					}
					arguments = arguments.Append(source).ToArray();
				}
				if (member is PropertyInfo && !writing && !byRef && receiver?.Writable == false
					&& !LuaEmit.IsReadOnly(type, accessor))
					return Value(Expression.Call(Read(slots[0], type), accessor, arguments));
				return Access(type, accessor, receiver, slots[0], replace, arguments, !readOnly, singleResult, rawResult: outputs != 0);
			}

			var info = operation switch
			{
				InvokeMemberBinder invocation => invocation.CallInfo,
				InvokeBinder invocation => invocation.CallInfo,
				_ => new CallInfo(signature.Length)
			};
			var callBody = LuaEmit.BindParameter(lua, Invoke, signature, info, supplied,
				item => item.Expression, InputType, false, module: module, outputs: outputs);
			if (result.IsByRefLike && callBody.Type == result)
				return callBody;
			callBody = Value(callBody);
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
		internal static Expression Access(Type type, MemberInfo member, LuaBorrow.Shape receiver, Expression target,
			bool replace, Expression[] arguments, bool writable, bool singleResult = false, bool rawResult = false)
		{
			var method = member as MethodInfo;
			var field = member as FieldInfo;
			var result = method?.ReturnType ?? field.FieldType;
			var address = !replace && (result.IsByRef || field != null && writable);
			var element = result.IsByRef ? result.GetElementType() : result;
			if (element.IsPointer || element.IsFunctionPointer || element.IsByRefLike && address || element.IsByRef)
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
			var call = Expression.Call(bridge, operands);
			if (singleResult && !address && !output.IsByRefLike)
				return Value(LuaEmit.SinglePropertyResult(call, output));
			// Output packing needs the declared CLR return, including void.
			return rawResult || output.IsByRefLike ? call : Value(call);
		}
	}
}
