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

			internal LocalInput(DynamicMetaObject input, DynamicMetaObject reference)
				: base(input.Expression, input.Restrictions, input.Value)
				=> Reference = reference;
		}

		private readonly int?[] aliases;

		internal LuaModuleBinder(CallSiteBinder binder, int?[] aliases = null)
		{
			Binder = binder;
			this.aliases = aliases;
		}

		internal static DynamicExpression Dynamic(Expression module, CallSiteBinder binder, IEnumerable<Expression> args, int?[] aliases = null)
		{
			if (module == null)
			{
				// Standalone lambdas need the same dispatch guard as module calls.
				if (binder is not (InvokeBinder or InvokeMemberBinder) || !args.Any(a => a.Type == typeof(LuaReference)))
					return Expression.Dynamic(binder, binder is ConvertBinder convert ? convert.Type : typeof(object), args);
				module = Expression.Constant(null, typeof(Assembly));
			}
			// CallInfo equality ignores local identity. An aliasing site needs its
			// own rules even if argument types, count and names all match.
			var wrapped = aliases == null
				? binders.GetValue(binder, b => new LuaModuleBinder(b))
				: new LuaModuleBinder(binder, aliases);
			return Expression.Dynamic(wrapped, wrapped.ReturnType, args.Append(module));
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
				Lua.LuaGetMemberBinder b => new Lua.LuaGetMemberBinder(b.Lua, b.Name, module),
				Lua.LuaSetMemberBinder b => new Lua.LuaSetMemberBinder(b.Lua, b.Name, module),
				Lua.LuaInvokeMemberBinder b => new Lua.LuaInvokeMemberBinder(b.Lua, b.Name, b.CallInfo, module),
				Lua.LuaGetIndexBinder b => new Lua.LuaGetIndexBinder(b.Lua, b.CallInfo, module),
				Lua.LuaSetIndexBinder b => new Lua.LuaSetIndexBinder(b.Lua, b.CallInfo, module),
				Lua.LuaInvokeBinder b => new Lua.LuaInvokeBinder(b.Lua, b.CallInfo, module),
				Lua.LuaConvertBinder b => new Lua.LuaConvertBinder(b.Lua, b.Type, module),
				_ => throw new System.InvalidOperationException()
			};
			// Custom dispatchers, including LuaTable.OnCall, accept arbitrary
			// objects. Bind a ref call to an actual CLR signature instead.
			if (binder is InvokeBinder or InvokeMemberBinder &&
				target.Value is IDynamicMetaObjectProvider and not (LuaMethod or LuaOverloadedMethod or LuaType) &&
				args.Any(a => a.Value is LuaReference))
				target = new DynamicMetaObject(target.Expression, target.Restrictions, target.Value);

			var inputs = args[..^1];
			if (aliases != null)
			{
				var offset = inputs.Length - aliases.Length; // table calls prepend self
				for (var i = 0; i < aliases.Length; i++)
					if (aliases[i] is int index)
						inputs[offset + i] = new LocalInput(inputs[offset + i], inputs[offset + index]);
			}
			var rule = binder.Bind(target, inputs);
			var guard = BindingRestrictions.GetInstanceRestriction(identity.Expression, module);
			return new DynamicMetaObject(rule.Expression, guard.Merge(rule.Restrictions));
		}
	}
}
