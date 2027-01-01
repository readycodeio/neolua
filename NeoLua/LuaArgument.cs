using System;

namespace Neo.IronLua
{
	/// <summary>One argument to <see cref="Lua.RtInvoke"/>. The default value represents Lua nil.</summary>
	public readonly struct LuaArgument
	{
		/// <summary>The prepared value for use in a Lua global, table or callback.</summary>
		public object Value { get; }

		private LuaArgument(object value) => Value = value;

		/// <summary>Copy a value now. Lua receives a read-only struct snapshot and can use clone to edit a copy.</summary>
		public static LuaArgument ByValue<T>(T value) where T : struct
			=> new(LuaStruct.Box(value));

		/// <summary>Copy a boxed value obtained through reflection. Pass the declared value type,
		/// including any nullable wrapper. Reference-typed members use <see cref="ByReference{T}"/>.</summary>
		public static LuaArgument ByValue(object value, Type declaredType)
		{
			ArgumentNullException.ThrowIfNull(declaredType);
			var type = Nullable.GetUnderlyingType(declaredType) ?? declaredType;
			if (!type.IsValueType || type == typeof(void) || type.IsByRefLike || type.ContainsGenericParameters)
				throw new ArgumentException("Expected a boxable CLR value type.", nameof(declaredType));
			if (value == null && type != declaredType)
				return default;
			if (value?.GetType() != type)
				throw new ArgumentException($"Expected a boxed {type.Name}.", nameof(value));
			return new LuaArgument(LuaStruct.Element(value, type));
		}

		/// <summary>Share the original reference, preserving the identity and permissions of any existing box.</summary>
		public static LuaArgument ByReference<T>(T value) where T : class
			=> new(value);

		/// <summary>Pass a <see langword="bool"/> argument.</summary>
		public static implicit operator LuaArgument(bool value) => new(value);
		/// <summary>Pass a <see langword="char"/> argument.</summary>
		public static implicit operator LuaArgument(char value) => new(value);
		/// <summary>Pass a <see langword="sbyte"/> argument.</summary>
		public static implicit operator LuaArgument(sbyte value) => new(value);
		/// <summary>Pass a <see langword="byte"/> argument.</summary>
		public static implicit operator LuaArgument(byte value) => new(value);
		/// <summary>Pass a <see langword="short"/> argument.</summary>
		public static implicit operator LuaArgument(short value) => new(value);
		/// <summary>Pass a <see langword="ushort"/> argument.</summary>
		public static implicit operator LuaArgument(ushort value) => new(value);
		/// <summary>Pass a <see langword="int"/> argument.</summary>
		public static implicit operator LuaArgument(int value) => new(value);
		/// <summary>Pass a <see langword="uint"/> argument.</summary>
		public static implicit operator LuaArgument(uint value) => new(value);
		/// <summary>Pass a <see langword="long"/> argument.</summary>
		public static implicit operator LuaArgument(long value) => new(value);
		/// <summary>Pass a <see langword="ulong"/> argument.</summary>
		public static implicit operator LuaArgument(ulong value) => new(value);
		/// <summary>Pass a <see langword="nint"/> argument.</summary>
		public static implicit operator LuaArgument(nint value) => new(value);
		/// <summary>Pass a <see langword="nuint"/> argument.</summary>
		public static implicit operator LuaArgument(nuint value) => new(value);
		/// <summary>Pass a <see langword="float"/> argument.</summary>
		public static implicit operator LuaArgument(float value) => new(value);
		/// <summary>Pass a <see langword="double"/> argument.</summary>
		public static implicit operator LuaArgument(double value) => new(value);
		/// <summary>Pass a <see langword="decimal"/> argument.</summary>
		public static implicit operator LuaArgument(decimal value) => new(value);
		/// <summary>Pass a <see langword="string"/> argument.</summary>
		public static implicit operator LuaArgument(string value) => new(value);
	}
}
