using System;
using System.Runtime.CompilerServices;

namespace Neo.IronLua
{
	// Only fresh boxes produced by a value-to-Lua conversion are marked. The weak
	// keys use identity and cannot keep a snapshot (or its referents) alive.
	internal static class LuaStruct
	{
		private static readonly ConditionalWeakTable<object, object> snapshots = new();
		private static readonly object marker = new();

		internal static bool IsStruct(Type type)
			=> type.IsValueType && !type.IsPrimitive && !type.IsEnum && !type.IsByRefLike
				&& type != typeof(void) && type != typeof(decimal);

		internal static bool IsSnapshot(object value)
			=> value != null && snapshots.TryGetValue(value, out _);

		internal static object Box<T>(T value)
		{
			object box = value;
			if (box != null && IsStruct(typeof(T)) && IsStruct(box.GetType()))
				snapshots.Add(box, marker);
			return box;
		}
	}
}
