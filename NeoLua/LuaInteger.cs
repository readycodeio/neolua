using System;
using System.Globalization;

namespace Neo.IronLua
{
	// A Lua integer has the full signed 64-bit range. Its distinct type survives
	// storage in object slots without changing the meaning of a long from the host.
	internal readonly struct LuaInteger : IEquatable<LuaInteger>, IConvertible, IFormattable
	{
		public readonly long Value;
		public LuaInteger(long value) => Value = value;

		internal static object Compact(long value)
			=> value >= int.MinValue && value <= int.MaxValue ? (object)(int)value : value;

		internal static object ToClr(object value)
			=> value is LuaInteger number ? Compact(number.Value) : value;

		public bool Equals(LuaInteger other) => Value == other.Value;
		public override bool Equals(object obj) => obj is LuaInteger other && Equals(other);
		public override int GetHashCode() => Value.GetHashCode();
		public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
		public string ToString(string format, IFormatProvider provider) => Value.ToString(format, provider);

		// Library functions also accept numeric arguments through System.Convert.
		TypeCode IConvertible.GetTypeCode() => TypeCode.Int64;
		bool IConvertible.ToBoolean(IFormatProvider provider) => Value != 0;
		byte IConvertible.ToByte(IFormatProvider provider) => checked((byte)Value);
		char IConvertible.ToChar(IFormatProvider provider) => checked((char)Value);
		DateTime IConvertible.ToDateTime(IFormatProvider provider) => throw new InvalidCastException();
		decimal IConvertible.ToDecimal(IFormatProvider provider) => Value;
		double IConvertible.ToDouble(IFormatProvider provider) => Value;
		short IConvertible.ToInt16(IFormatProvider provider) => checked((short)Value);
		int IConvertible.ToInt32(IFormatProvider provider) => checked((int)Value);
		long IConvertible.ToInt64(IFormatProvider provider) => Value;
		sbyte IConvertible.ToSByte(IFormatProvider provider) => checked((sbyte)Value);
		float IConvertible.ToSingle(IFormatProvider provider) => Value;
		string IConvertible.ToString(IFormatProvider provider) => Value.ToString(provider);
		ushort IConvertible.ToUInt16(IFormatProvider provider) => checked((ushort)Value);
		uint IConvertible.ToUInt32(IFormatProvider provider) => checked((uint)Value);
		ulong IConvertible.ToUInt64(IFormatProvider provider) => checked((ulong)Value);
		object IConvertible.ToType(Type type, IFormatProvider provider) => Convert.ChangeType(Value, type, provider);
	}
}
