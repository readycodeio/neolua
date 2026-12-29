using System.Collections.Generic;
using System.Dynamic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Neo.IronLua
{
	// Keep the module outside the operands seen by the target meta-object.
	// One binder and its DLR cache can then serve chunks run by many modules.
	internal sealed class LuaModuleBinder : DynamicMetaObjectBinder
	{
		private static readonly ConditionalWeakTable<CallSiteBinder, LuaModuleBinder> binders = new();
		internal CallSiteBinder Binder { get; }
		public override System.Type ReturnType => Binder is ConvertBinder convert ? convert.Type : typeof(object);

		// The value still participates in overload selection as an ordinary input.
		// A selected in/ref readonly parameter can instead use the sibling address.
		internal sealed class LocalInput : DynamicMetaObject
		{
			internal DynamicMetaObject Reference { get; }
			internal System.Type Annotation { get; }

			internal LocalInput(DynamicMetaObject input, DynamicMetaObject reference, System.Type annotation)
				: base(input.Expression, input.Restrictions, input.Value)
			{
				Reference = reference;
				Annotation = annotation;
			}
		}

		private readonly int?[] aliases;
		private readonly System.Type[] annotations;
		internal System.Type[] Annotations => annotations;
		internal int?[] Aliases => aliases;

		internal LuaModuleBinder(CallSiteBinder binder, int?[] aliases = null, System.Type[] annotations = null)
		{
			Binder = binder;
			this.aliases = aliases;
			this.annotations = annotations;
		}

		internal static DynamicExpression Dynamic(Expression module, CallSiteBinder binder, IEnumerable<Expression> args, int?[] aliases = null, System.Type[] annotations = null)
		{
			if (module == null)
			{
				// Standalone lambdas need the same dispatch guard as module calls.
				if (binder is not (InvokeBinder or InvokeMemberBinder) || annotations == null && !args.Any(a => a.Type == typeof(LuaReference)))
					return Expression.Dynamic(binder, binder is ConvertBinder convert ? convert.Type : typeof(object), args);
				module = Expression.Constant(null, typeof(Assembly));
			}
			// CallInfo equality ignores both local identity and explicit types.
			// Keep these rules local to their call site.
			var wrapped = aliases == null && annotations == null
				? binders.GetValue(binder, b => new LuaModuleBinder(b))
				: new LuaModuleBinder(binder, aliases, annotations);
			return Expression.Dynamic(wrapped, wrapped.ReturnType, args.Append(module));
		}

		// Ordinary and borrowed calls share the same explicit argument indices.
		internal static System.Type MapInputs(DynamicMetaObject[] inputs, System.Type[] annotations, int?[] aliases, LuaMemberAccess module)
		{
			if (annotations != null || aliases != null)
			{
				var count = annotations?.Length ?? aliases.Length;
				var offset = inputs.Length - count; // table calls prepend self
				for (var i = 0; i < count; i++)
				{
					var annotation = annotations?[i];
					if (annotation != null && !LuaMemberAccess.CanAccess(annotation, module))
						return annotation;
					if (annotation != null && aliases?[i] == null)
						inputs[offset + i] = new LocalInput(inputs[offset + i], null, annotation);
				}
				// Resolve aliases only after wrapping their source arguments.
				if (aliases != null)
					for (var i = 0; i < count; i++)
						if (aliases[i] is int index)
							inputs[offset + i] = new LocalInput(inputs[offset + i], inputs[offset + index], annotations?[i]);
			}
			return null;
		}

		public override DynamicMetaObject Bind(DynamicMetaObject target, DynamicMetaObject[] args)
		{
			// Numeric operators and conversions cannot name a module-specific member.
			// The original operand restrictions already guard the numeric types.
			if (LuaEmit.IsLuaNumber(target.LimitType) && (Binder is Lua.LuaUnaryOperationBinder
				|| Binder is Lua.LuaBinaryOperationBinder && LuaEmit.IsLuaNumber(args[0].LimitType)
				|| Binder is Lua.LuaConvertBinder convert && LuaEmit.IsLuaNumber(convert.Type)))
				return ((DynamicMetaObjectBinder)Binder).Bind(target, args[..^1]);

			var identity = args[^1];
			var module = (Assembly)identity.Value;
			DynamicMetaObjectBinder binder = Binder switch
			{
				Lua.LuaUnaryOperationBinder b => new Lua.LuaUnaryOperationBinder(b.Lua, b.Operation, module),
				Lua.LuaBinaryOperationBinder b => new Lua.LuaBinaryOperationBinder(b.Lua, b.Operation, b.IsInteger, module),
				Lua.LuaGetMemberBinder b => new Lua.LuaGetMemberBinder(b.Lua, b.Name, module, b.ReadMode),
				Lua.LuaSetMemberBinder b => new Lua.LuaSetMemberBinder(b.Lua, b.Name, module),
				Lua.LuaInvokeMemberBinder b => new Lua.LuaInvokeMemberBinder(b.Lua, b.Name, b.CallInfo, module),
				Lua.LuaGetIndexBinder b => new Lua.LuaGetIndexBinder(b.Lua, b.CallInfo, module, b.SingleResult),
				Lua.LuaSetIndexBinder b => new Lua.LuaSetIndexBinder(b.Lua, b.CallInfo, module),
				Lua.LuaInvokeBinder b => new Lua.LuaInvokeBinder(b.Lua, b.CallInfo, module),
				Lua.LuaConvertBinder b => new Lua.LuaConvertBinder(b.Lua, b.Type, module),
				_ => throw new System.InvalidOperationException()
			};
			if (binder is InvokeBinder or InvokeMemberBinder && target.Value is ILuaMethodProvider &&
				args.Any(a => a.Value is LuaReference))
				return BindProvider(target, args[..^1], identity, binder);

			// Custom dispatchers, including LuaTable.OnCall, accept arbitrary
			// objects. Bind a ref call to an actual CLR signature instead.
			if (binder is InvokeBinder or InvokeMemberBinder &&
				target.Value is IDynamicMetaObjectProvider and not (LuaMethod or LuaOverloadedMethod or LuaType) &&
				args.Any(a => a.Value is LuaReference))
				target = new DynamicMetaObject(target.Expression, target.Restrictions, target.Value);

			var inputs = args[..^1];
			if (MapInputs(inputs, annotations, aliases, module) is System.Type denied)
				return new DynamicMetaObject(Lua.ThrowExpression($"Argument type '{denied}' is inaccessible."),
					BindingRestrictions.GetInstanceRestriction(identity.Expression, module));
			var rule = binder.Bind(target, inputs);
			var guard = BindingRestrictions.GetInstanceRestriction(identity.Expression, module);
			return new DynamicMetaObject(rule.Expression, guard.Merge(rule.Restrictions));
		}

		// Resolve on each receiver, then let the ordinary CLR call site bind the actual method.
		// Reference slots never enter a host-supplied argument array.
		private DynamicMetaObject BindProvider(DynamicMetaObject target, DynamicMetaObject[] inputs,
			DynamicMetaObject module, DynamicMetaObjectBinder binder)
		{
			var provider = Expression.Convert(target.Expression, typeof(ILuaMethodProvider));
			var name = (binder as InvokeMemberBinder)?.Name;
			var method = Expression.Call(provider, nameof(ILuaMethodProvider.ResolveMethod), null,
				Expression.Constant(name, typeof(string)));
			var args = new List<Expression> { method };
			var writes = new List<Expression>();
			var guard = BindingRestrictions.GetTypeRestriction(target.Expression, target.LimitType);
			foreach (var input in inputs)
			{
				var slot = input.Expression;
				var isRef = Expression.TypeIs(slot, typeof(LuaReference));
				if (input.Value is LuaReference)
				{
					guard = guard.Merge(BindingRestrictions.GetExpressionRestriction(isRef));
					var reference = Expression.Convert(slot, typeof(LuaReference));
					args.Add(reference);
					writes.Add(Expression.Call(reference, nameof(LuaReference.WrapResult), null, provider));
				}
				else
				{
					guard = guard.Merge(BindingRestrictions.GetExpressionRestriction(Expression.Not(isRef)));
					args.Add(Expression.Call(provider, nameof(ILuaMethodProvider.Unwrap), null, Lua.EnsureType(slot, typeof(object))));
				}
			}
			var invoke = new Lua.LuaInvokeBinder(((ILuaBinder)binder).Lua, new CallInfo(inputs.Length));
			var call = Dynamic(module.Expression, invoke, args, aliases, annotations);
			var result = Expression.Variable(typeof(object));
			return new DynamicMetaObject(Expression.Block(new[] { result },
				writes.Prepend(Expression.Assign(result, call)).Append(result)), guard);
		}
	}
}
