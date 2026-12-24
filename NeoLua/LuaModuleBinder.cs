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

		internal LuaModuleBinder(CallSiteBinder binder)
			=> Binder = binder;

		internal static DynamicExpression Dynamic(Expression module, CallSiteBinder binder, IEnumerable<Expression> args)
		{
			if (module == null)
				return Expression.Dynamic(binder, binder is ConvertBinder convert ? convert.Type : typeof(object), args);
			var wrapped = binders.GetValue(binder, b => new LuaModuleBinder(b));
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
			var rule = binder.Bind(target, args[..^1]);
			var guard = BindingRestrictions.GetInstanceRestriction(identity.Expression, module);
			return new DynamicMetaObject(rule.Expression, guard.Merge(rule.Restrictions));
		}
	}
}
