using System;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;

namespace Neo.IronLua
{
	internal static partial class Parser
	{
		private sealed class CallbackSignature
		{
			public ParameterInfo[] Parameters;
			public Type ReturnType;

			public ParameterExpression Register(LambdaScope scope, int index, Token token)
			{
				var type = Parameters[index].ParameterType;
				var parameter = scope.RegisterParameter(type, token.Value);
				if (!type.IsByRefLike)
				{
					// Keep the delegate signature, but give Lua a writable dynamic
					// binding. EnsureType also preserves the CLR snapshot boundary.
					var local = scope.RegisterVariable(typeof(object), token.Value);
					scope.RegisterCandidate(local);
					scope.AddExpression(Expression.Assign(local, Lua.EnsureType(parameter, typeof(object))));
				}
				return parameter;
			}
		}

		private static CallbackSignature GetCallbackSignature(Scope scope, PrefixMemberInfo call, ArgumentsList arguments, Token name, ILuaLexer code)
		{
			if (code is not LuaLexer lexer || call.Member == null || call.Arguments != null || call.Indices != null ||
				scope.Options.GetType() != typeof(LuaCompileOptions) || scope.Options.DynamicSandbox != null)
				return null;

			// Inspect metadata only. Count even internal competitors since the caller's
			// module can change at runtime. Never guess which overload will win.
			var receiver = call.Instance;
			if (call.MethodMember && LuaEmit.IsDynamicType(receiver.Type))
				return null;
			var type = call.MethodMember ? LuaType.GetType(receiver.Type) : (receiver as ConstantExpression)?.Value as LuaType;
			if (type?.Type?.IsVisible != true)
				return null;
			var search = call.MethodMember ? LuaMethodEnumerate.Typed : LuaMethodEnumerate.Static;
			using var members = type.EnumerateMembers<MemberInfo>(search, call.Member, false, LuaMemberAccess.All, scope.Runtime.Extensions).GetEnumerator();
			if (!members.MoveNext() || members.Current is not MethodInfo method || members.MoveNext() ||
				!LuaMemberAccess.CanAccess(method, null) || method.ContainsGenericParameters || method.IsStatic == call.MethodMember)
				return null;

			var parameters = method.GetParameters();
			if (parameters.Any(p => p.ParameterType.IsByRef))
				return null;
			var callback = arguments.NextParameter(parameters, name)?.ParameterType;
			if (callback?.IsVisible != true || callback.BaseType != typeof(MulticastDelegate))
				return null;
			var invoke = callback.GetMethod("Invoke");
			if (invoke == null || invoke.ReturnType.IsByRefLike || !Supported(invoke.ReturnType))
				return null;
			var expected = invoke.GetParameters();
			if (expected.Any(p => !Supported(p.ParameterType)) ||
				invoke.ReturnType != typeof(object) && invoke.ReturnType.IsAssignableFrom(typeof(LuaResult)) && expected.All(p => !p.ParameterType.IsValueType))
				return null;

			// A dynamic argument could redirect a call to a derived overload.
			var requireLast = call.MethodMember && !receiver.Type.IsSealed;
			if (requireLast && arguments.Expressions.Any(arg => LuaEmit.IsDynamicType(arg.Type) || arg.Type == typeof(LuaReference)))
				return null;
			var signature = new CallbackSignature { Parameters = expected, ReturnType = invoke.ReturnType };
			return IsDirectCallback(lexer, requireLast) ? signature : null;

			static bool Supported(Type type)
				=> type.IsVisible && !type.IsByRef && !type.IsPointer && !type.IsFunctionPointer;
		}

		// In f(function(...) ... end(...)) the argument is the result of a call.
		// Only use a delegate signature when the function itself is the argument.
		private static bool IsDirectCallback(LuaLexer lexer, bool requireLast)
		{
			var depth = 1;
			var previous = LuaToken.KwFunction;
			foreach (var token in lexer.ReadAhead())
			{
				if (depth == 0)
					return token.Typ == LuaToken.BracketClose || !requireLast && token.Typ == LuaToken.Comma;
				if (token.Typ == LuaToken.KwEnd)
					depth--;
				else if (token.Typ is LuaToken.KwIf or LuaToken.KwDo ||
					token.Typ == LuaToken.KwFunction && previous != LuaToken.Colon)
					depth++;
				previous = token.Typ;
			}
			return false;
		}
	}
}
