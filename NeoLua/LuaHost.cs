using System.Collections;

namespace Neo.IronLua
{
	/// <summary>Opt a dynamic collection into CLR iteration even if it has an invocation binder.</summary>
	public interface ILuaEnumerable : IEnumerable { }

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
