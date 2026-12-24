using System;
using System.Linq.Expressions;
using System.Runtime.InteropServices;

namespace Neo.IronLua
{
	// An addressable Lua local. Only the unmanaged scalar fields overlap.
	// Keep LuaInteger provenance separate from the CLR width of a borrowed field.
	internal struct LuaValue
	{
		[StructLayout(LayoutKind.Explicit)]
		private struct Scalar
		{
			[FieldOffset(0)] internal bool Boolean;
			[FieldOffset(0)] internal char Char;
			[FieldOffset(0)] internal sbyte SByte;
			[FieldOffset(0)] internal byte Byte;
			[FieldOffset(0)] internal short Int16;
			[FieldOffset(0)] internal ushort UInt16;
			[FieldOffset(0)] internal int Int32;
			[FieldOffset(0)] internal uint UInt32;
			[FieldOffset(0)] internal long Int64;
			[FieldOffset(0)] internal ulong UInt64;
			[FieldOffset(0)] internal float Single;
			[FieldOffset(0)] internal double Double;
		}

		private const byte Pinned = 0x80;
		private const byte Integer = 0x40;
		private byte kind;
		private Scalar scalar;
		internal object Box;

		private TypeCode Code => (TypeCode)(kind & ~(Integer | Pinned));
		internal bool IsPinned => (kind & Pinned) != 0;
		internal bool IsLuaInteger => (kind & Integer) != 0;
		internal void Release() => kind = (byte)(kind & ~Pinned);

		internal static bool IsScalar(Type type)
			=> !type.IsEnum && Type.GetTypeCode(type) is >= TypeCode.Boolean and <= TypeCode.Double;

		// Avoid boxing the common scalar cases on every dynamic rule check.
		internal Type BindingType
		{
			get
			{
				if (IsLuaInteger)
				{
					if (Code == TypeCode.Int64)
						return LuaEmit.FitsInt32(new LuaInteger(scalar.Int64)) ? typeof(int) : typeof(long);
					return LuaEmit.ClrArgumentType(Read());
				}
				return Code switch
				{
					TypeCode.Boolean => typeof(bool),
					TypeCode.Char => typeof(char),
					TypeCode.SByte => typeof(sbyte),
					TypeCode.Byte => typeof(byte),
					TypeCode.Int16 => typeof(short),
					TypeCode.UInt16 => typeof(ushort),
					TypeCode.Int32 => typeof(int),
					TypeCode.UInt32 => typeof(uint),
					TypeCode.Int64 => typeof(long),
					TypeCode.UInt64 => typeof(ulong),
					TypeCode.Single => typeof(float),
					TypeCode.Double => typeof(double),
					_ => Box?.GetType()
				};
			}
		}

		internal object Read()
		{
			if (IsLuaInteger && Code == TypeCode.Int64)
				return new LuaInteger(scalar.Int64);
			object value = Code switch
			{
				TypeCode.Boolean => scalar.Boolean,
				TypeCode.Char => scalar.Char,
				TypeCode.SByte => scalar.SByte,
				TypeCode.Byte => scalar.Byte,
				TypeCode.Int16 => scalar.Int16,
				TypeCode.UInt16 => scalar.UInt16,
				TypeCode.Int32 => scalar.Int32,
				TypeCode.UInt32 => scalar.UInt32,
				TypeCode.Int64 => scalar.Int64,
				TypeCode.UInt64 => scalar.UInt64,
				TypeCode.Single => scalar.Single,
				TypeCode.Double => scalar.Double,
				_ => Box
			};
			return IsLuaInteger && !(value is ulong u && u > long.MaxValue)
				? new LuaInteger(Convert.ToInt64(value)) : value;
		}

		internal void Write(object value, bool pin = false, bool luaInteger = false)
		{
			if (value is LuaInteger integer)
			{
				scalar.Int64 = integer.Value;
				Box = null;
				kind = (byte)((byte)TypeCode.Int64 | Integer | (pin ? Pinned : 0));
				return;
			}
			var code = value == null || value.GetType().IsEnum ? TypeCode.Object : Type.GetTypeCode(value.GetType());
			kind = (byte)((byte)code | (pin ? Pinned : 0) | (luaInteger ? Integer : 0));
			Box = null;
			switch (code)
			{
				case TypeCode.Boolean: scalar.Boolean = (bool)value; break;
				case TypeCode.Char: scalar.Char = (char)value; break;
				case TypeCode.SByte: scalar.SByte = (sbyte)value; break;
				case TypeCode.Byte: scalar.Byte = (byte)value; break;
				case TypeCode.Int16: scalar.Int16 = (short)value; break;
				case TypeCode.UInt16: scalar.UInt16 = (ushort)value; break;
				case TypeCode.Int32: scalar.Int32 = (int)value; break;
				case TypeCode.UInt32: scalar.UInt32 = (uint)value; break;
				case TypeCode.Int64: scalar.Int64 = (long)value; break;
				case TypeCode.UInt64: scalar.UInt64 = (ulong)value; break;
				case TypeCode.Single: scalar.Single = (float)value; break;
				case TypeCode.Double: scalar.Double = (double)value; break;
				default: Box = value; break;
			}
		}

		internal static Expression ScalarAddress(Expression storage, Type type)
			=> Expression.Field(Expression.Field(storage, nameof(scalar)), Type.GetTypeCode(type).ToString());
	}
}
