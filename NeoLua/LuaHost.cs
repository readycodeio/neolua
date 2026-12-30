using System;
using System.Collections;
using System.Collections.Generic;
using System.Dynamic;
using System.Reflection;

namespace Neo.IronLua
{
	/// <summary>Opt a dynamic collection into CLR iteration even if it has an invocation binder.
	/// An IEnumerator&lt;LuaResult&gt; supplies one explicit list of Lua values per iteration.</summary>
	public interface ILuaEnumerable : IEnumerable { }

	/// <summary>Supply result lists directly to a Lua for loop. A cursor can reuse its own
	/// result list after MoveNext because the loop copies each value into its locals.</summary>
	public interface ILuaRowEnumerable : ILuaEnumerable
	{
		IEnumerator<LuaResult> GetLuaRows();
	}

	public partial class Lua
	{
		/// <summary>Resolve a host's methods or constructors against unwrapped positional arguments.
		/// Include the receiver of an extension method as the first argument. For open generic methods,
		/// typeArguments fixes a prefix of type parameters before inferring the rest. No method is invoked.</summary>
		public static MethodBase RtResolveOverload(IEnumerable<MethodBase> candidates, object[] arguments, Type[] typeArguments = null)
			=> LuaEmit.FindMember(candidates, new CallInfo(arguments.Length), arguments,
				value => LuaEmit.ClrArgumentType(value) ?? typeof(object), false, typeArguments: typeArguments);
	}

	/// <summary>A host wrapper that can supply a real CLR signature for calls with ref or out arguments.</summary>
	public interface ILuaMethodProvider
	{
		/// <summary>Return a LuaMethod or LuaOverloadedMethod. A null name means the target itself is callable.</summary>
		ILuaMethod ResolveMethod(string name);
		/// <summary>Convert an ordinary argument to the underlying CLR value.</summary>
		object Unwrap(object value);
		/// <summary>Expose a value written into an untyped Lua local.</summary>
		object Wrap(object value);
	}

	/// <summary>A host wrapper that represents an immutable value or an object reference.</summary>
	public interface ILuaValueProxy
	{
		/// <summary>Underlying CLR value for cloning. Proxies for value types must implement stable value equality and hashing.</summary>
		object Value { get; }
	}
}
