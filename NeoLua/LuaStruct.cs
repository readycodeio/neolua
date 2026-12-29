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
				&& type != typeof(void) && type != typeof(decimal) && type != typeof(LuaInteger);

		internal static bool CanHoldBox(Type type)
			=> type == typeof(object) || type == typeof(ValueType) || type.IsInterface;

		internal static bool IsSnapshot(object value)
			=> value != null && value is not LuaInteger && snapshots.TryGetValue(value, out _);

		internal static bool HasValueKey(object value)
			=> value is ILuaValueProxy proxy ? proxy.Value is ValueType : value is ValueType && IsSnapshot(value);

		// Even implicit CLR calls can mutate the receiver or retain a boxed argument.
		internal static object CopySnapshot(object value)
			=> value is ValueType && IsSnapshot(value) ? RuntimeHelpers.GetObjectValue(value) : value;

		internal static bool ValueEquals(object left, object right)
			=> ReferenceEquals(left, right) || Equals(CopySnapshot(left), CopySnapshot(right));

		// IEnumerator.Current erases element types. Keep object collections intact.
		internal static Type ElementType(System.Collections.IEnumerable source)
		{
			var type = source.GetType();
			Type element = type.GetElementType();
			if (element == null)
			{
				foreach (var contract in type.GetInterfaces())
				{
					if (!contract.IsGenericType || contract.GetGenericTypeDefinition() != typeof(System.Collections.Generic.IEnumerable<>))
						continue;
					if (element != null)
						return null; // No single declared element type.
					element = contract.GenericTypeArguments[0];
				}
			}
			return element != null && IsStruct(element) ? element : null;
		}

		// A custom enumerator can return the same box more than once. Never
		// mark its storage as a snapshot or make its aliases readonly.
		internal static object Element(object current, Type type)
			=> MarkBox(RuntimeHelpers.GetObjectValue(current), type);

		internal static object RequireBox(object result, bool writable)
			=> result ?? throw new LuaRuntimeException(writable ? "IBoxableMutable.BoxMutable() returned null." : "IBoxable.Box() returned null.", null);

		// Explicit object conversion can see a snapshot already carried in an
		// internal CLR box. Host objects and previously exported handles keep
		// their identity. A non-readonly hook must not mutate the snapshot.
		private static object ExportSnapshot(object value)
			=> RequireBox(((IBoxable)RuntimeHelpers.GetObjectValue(value)).Box(), false);

		internal static object Export(object value)
			=> value is IBoxable && IsSnapshot(value) ? ExportSnapshot(value) : value;

		// The binder and final constructor field adjust result lists after
		// conversion. A list returned by a provider is one value, unlike the
		// original multiple results from a Lua call.
		internal static object SingleBox(object box)
			=> box is LuaResult or LuaVarArg ? new LuaResult(LuaResult.CopyMode.None, new[] { box }) : box;

		internal static object TableOperand(object value)
			=> value is IBoxable && IsSnapshot(value) ? SingleBox(ExportSnapshot(value)) : value;

		// Separate marker for direct table writes, which need no adjustment.
		internal static object TableValue(object value) => Export(value);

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
