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

		// Keep a Lua entry point for annotated functions whose CLR signature copies structs.
		private static readonly ConditionalWeakTable<Delegate, Delegate> bodies = new();

		internal static T Callback<T>(T callback, Delegate body) where T : Delegate
		{
			bodies.Add(callback, body);
			return callback;
		}

		internal static Delegate Body(Delegate callback)
			=> bodies.TryGetValue(callback, out var body) ? body : callback;

		internal static bool HasStructSignature(Type type)
		{
			if (!typeof(Delegate).IsAssignableFrom(type) || type.GetMethod("Invoke") is not System.Reflection.MethodInfo invoke)
				return false;
			if (IsStruct(invoke.ReturnType))
				return true;
			foreach (var p in invoke.GetParameters())
				if (IsStruct(p.ParameterType))
					return true;
			return false;
		}

		internal static bool IsStruct(Type type)
			=> type.IsValueType && !type.IsPrimitive && !type.IsEnum && !type.IsByRefLike
				&& type != typeof(void) && type != typeof(decimal);

		internal static bool IsSnapshot(object value)
			=> value != null && snapshots.TryGetValue(value, out _);

		// Even implicit CLR calls can mutate the receiver or retain a boxed argument.
		internal static object CopySnapshot(object value)
			=> value is ValueType && IsSnapshot(value) ? RuntimeHelpers.GetObjectValue(value) : value;

		internal static bool ValueEquals(object left, object right)
			=> ReferenceEquals(left, right) || Equals(CopySnapshot(left), CopySnapshot(right));

		internal static object Box<T>(T value)
			=> MarkBox(value, typeof(T));

		// Reflection has already boxed a by-value return. An object or interface
		// property can instead return an existing box, which must keep its identity.
		internal static object MarkBox(object box, Type declaredType)
		{
			if (box != null && IsStruct(declaredType) && IsStruct(box.GetType()))
				snapshots.Add(box, marker);
			return box;
		}
	}
}
