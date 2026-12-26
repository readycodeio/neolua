using System;

namespace Neo.IronLua
{
	/// <summary>Marks a value-returning method with no ordinary parameters for property-like access in Lua.</summary>
	/// <remarks>Reading the method by name invokes it. Lua code can also call it explicitly.</remarks>
	[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
	public sealed class LuaPropertyAttribute : Attribute
	{
	}
}
