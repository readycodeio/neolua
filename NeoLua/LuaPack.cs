// Binary format handling adapted from Lua 5.4.9 (lstrlib.c).
// Copyright (C) 1994-2026 Lua.org, PUC-Rio.
//
// Permission is hereby granted, free of charge, to any person obtaining
// a copy of this software and associated documentation files (the
// "Software"), to deal in the Software without restriction, including
// without limitation the rights to use, copy, modify, merge, publish,
// distribute, sublicense, and/or sell copies of the Software, and to
// permit persons to whom the Software is furnished to do so, subject to
// the following conditions:
//
// The above copyright notice and this permission notice shall be
// included in all copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
// EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
// MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT.
// IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY
// CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT,
// TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE
// SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Neo.IronLua
{
	internal static class LuaPack
	{
		// Lua measures the alignment of its widest scalar after a single byte.
		[StructLayout(LayoutKind.Sequential)]
		private struct NativeLayout
		{
			public byte Prefix;
			public double Number;
		}

		private static readonly int nativeAlignment = (int)Marshal.OffsetOf<NativeLayout>(nameof(NativeLayout.Number));
		private static readonly int longSize = Marshal.SizeOf<CLong>();

		private static LuaRuntimeException Error(string reason)
			=> new LuaRuntimeException(reason, 1, true);

		private static LuaRuntimeException ArgumentError(string method, int index, string reason)
			=> Error($"bad argument #{index} to 'string.{method}' ({reason})");

		private static string Text(string method, int index, object value)
			=> value switch
			{
				string text => text,
				object number when LuaEmit.IsLuaNumber(number.GetType()) => LuaGlobal.LuaToString(number),
				_ => throw ArgumentError(method, index, $"string expected, got {LuaGlobal.LuaTypeTest(value)}")
			};

		private static object Number(string method, int index, object value)
		{
			var number = value is string text ? Lua.RtParseLuaNumber(text, true) : value;
			if (number == null || !LuaEmit.IsLuaNumber(number.GetType()))
				throw ArgumentError(method, index, $"number expected, got {LuaGlobal.LuaTypeTest(value)}");
			return number;
		}

		private static long Integer(string method, int index, object value)
		{
			var number = LuaLibraryMath.tointeger(Number(method, index, value));
			if (number == null)
				throw ArgumentError(method, index, "number has no integer representation");
			return Convert.ToInt64(number);
		}

		private static string Format(string method, object[] args)
			=> args.Length > 0 ? Text(method, 1, args[0]) : throw ArgumentError(method, 1, "string expected, got no value");

		public static string pack([LuaArgumentList] params object[] args)
			=> Pack(Format(nameof(pack), args), new ArraySegment<object>(args, 1, args.Length - 1));

		public static int packsize([LuaArgumentList] params object[] args)
			=> PackSize(Format(nameof(packsize), args));

		public static LuaResult unpack([LuaArgumentList] params object[] args)
			=> Unpack(Format(nameof(unpack), args), args.AsSpan(1));

		private struct Reader
		{
			private readonly string method;
			private readonly string format;
			private int cursor;
			private int maxAlignment;
			public bool LittleEndian { get; private set; }

			public Reader(string method, string format)
			{
				this.method = method;
				this.format = format ?? throw ArgumentError(method, 1, "string expected, got nil");
				cursor = 0;
				maxAlignment = 1;
				LittleEndian = BitConverter.IsLittleEndian;
			}

			private int Digits(int fallback)
			{
				if (cursor == format.Length || !char.IsAsciiDigit(format[cursor]))
					return fallback;
				var value = 0;
				// Stop where Lua stops. Excess digits become invalid format options.
				while (cursor < format.Length && char.IsAsciiDigit(format[cursor]) && value <= (int.MaxValue - 9) / 10)
					value = value * 10 + (format[cursor++] - '0');
				return value;
			}

			private int Width(int fallback)
			{
				var width = Digits(fallback);
				if (width is < 1 or > 16)
					throw Error($"integral size ({width}) out of limits [1,16]");
				return width;
			}

			private (char kind, int size) Option()
			{
				var option = format[cursor++];
				switch (option)
				{
					case 'b': return ('i', 1);
					case 'B': return ('I', 1);
					case 'h': return ('i', sizeof(short));
					case 'H': return ('I', sizeof(short));
					case 'l': return ('i', longSize);
					case 'L': return ('I', longSize);
					case 'j': return ('i', sizeof(long));
					case 'J': return ('I', sizeof(long));
					case 'T': return ('I', IntPtr.Size);
					case 'i': case 'I': return (option, Width(sizeof(int)));
					case 'f': return ('f', sizeof(float));
					case 'n': case 'd': return ('d', sizeof(double));
					case 's': return ('s', Width(IntPtr.Size));
					case 'c':
						var size = Digits(-1);
						if (size < 0)
							throw Error("missing size for format option 'c'");
						return ('c', size);
					case 'z': case 'X': return (option, 0);
					case 'x': return ('x', 1);
					case ' ': break;
					case '<': LittleEndian = true; break;
					case '>': LittleEndian = false; break;
					case '=': LittleEndian = BitConverter.IsLittleEndian; break;
					case '!': maxAlignment = Width(nativeAlignment); break;
					default: throw Error($"invalid format option '{LuaString.OptionByte(format, cursor - 1)}'");
				}
				return (' ', 0);
			}

			private bool AtEnd => cursor == format.Length || format[cursor] == '\0';

			public bool Next(int position, out char kind, out int size, out int padding)
			{
				padding = 0;
				while (!AtEnd)
				{
					(kind, size) = Option();
					if (kind == ' ')
						continue;
					var alignment = kind == 'c' ? 1 : size;
					if (kind == 'X')
					{
						var next = AtEnd ? default : Option();
						if (next.kind == 'c' || next.size == 0)
							throw ArgumentError(method, 1, "invalid next option for option 'X'");
						alignment = next.size;
					}
					alignment = Math.Min(alignment, maxAlignment);
					if (alignment > 1)
					{
						if ((alignment & (alignment - 1)) != 0)
							throw ArgumentError(method, 1, "format asks for alignment not power of 2");
						padding = -position & (alignment - 1);
					}
					return true;
				}
				kind = default;
				size = 0;
				return false;
			}
		}

		internal static int PackSize(string format)
		{
			var reader = new Reader(nameof(packsize), format);
			var position = 0;
			while (reader.Next(position, out var kind, out var size, out var padding))
			{
				if (kind is 's' or 'z')
					throw ArgumentError(nameof(packsize), 1, "variable-length format");
				if (size + padding > int.MaxValue - position)
					throw ArgumentError(nameof(packsize), 1, "format result too large");
				position += size + padding;
			}
			return position;
		}

		internal static string Pack(string format, ArraySegment<object> args)
		{
			// Validate the full layout before allocating, including variable-length
			// fields and any malformed suffix following a large fixed-width field.
			var length = PackFields(format, args, Span<byte>.Empty);
			Span<byte> output = length <= 256 ? stackalloc byte[length] : new byte[length];
			PackFields(format, args, output);
			return LuaString.Decode(output);
		}

		private static int PackFields(string format, ArraySegment<object> args, Span<byte> output)
		{
			const int maxStringLength = 0x3FFFFFDF; // CoreCLR string length limit
			var reader = new Reader(nameof(pack), format);
			var position = 0;
			var argument = 0;
			while (reader.Next(position, out var kind, out var size, out var padding))
			{
				if (size + padding > maxStringLength - position)
					throw ArgumentError(nameof(pack), 1, "format result too large");
				if (!output.IsEmpty)
					output.Slice(position, padding).Clear();
				position += padding;
				var field = output.IsEmpty ? Span<byte>.Empty : output.Slice(position, size);
				position += size;
				if (kind is 'x' or 'X')
				{
					field.Clear();
					continue;
				}

				var index = argument + 2;
				// Lua's pack buffer places a nil sentinel after the last argument.
				var value = argument < args.Count ? args[argument++] : null;
				switch (kind)
				{
					case 'i': case 'I':
						var integer = Integer(nameof(pack), index, value);
						if (size < sizeof(long))
						{
							var limit = 1L << (size * 8 - 1);
							if (kind == 'i' && (integer < -limit || integer >= limit))
								throw ArgumentError(nameof(pack), index, "integer overflow");
							if (kind == 'I' && (ulong)integer >= (ulong)limit * 2)
								throw ArgumentError(nameof(pack), index, "unsigned overflow");
						}
						WriteBits(field, integer, reader.LittleEndian, kind == 'i');
						break;
					case 'f': case 'd':
						var number = Convert.ToDouble(Number(nameof(pack), index, value));
						var bits = kind == 'f' ? BitConverter.SingleToInt32Bits((float)number) : BitConverter.DoubleToInt64Bits(number);
						WriteBits(field, bits, reader.LittleEndian, false);
						break;
					case 'c':
						var fixedText = LuaString.Bytes(Text(nameof(pack), index, value));
						if (fixedText.Length > size)
							throw ArgumentError(nameof(pack), index, "string longer than given size");
						if (!output.IsEmpty)
						{
							fixedText.CopyTo(field);
							field[fixedText.Length..].Clear();
						}
						break;
					case 's': case 'z':
						var text = LuaString.Bytes(Text(nameof(pack), index, value));
						if (kind == 's')
						{
							if (size < sizeof(int) && text.Length >= 1 << (size * 8))
								throw ArgumentError(nameof(pack), index, "string length does not fit in given size");
							WriteBits(field, text.Length, reader.LittleEndian, false);
						}
						else if (text.Contains((byte)0))
							throw ArgumentError(nameof(pack), index, "string contains zeros");
						var extra = text.Length + (kind == 'z' ? 1 : 0);
						if (extra > maxStringLength - position)
							throw ArgumentError(nameof(pack), 1, "format result too large");
						if (!output.IsEmpty)
						{
							text.CopyTo(output[position..]);
							if (kind == 'z')
								output[position + text.Length] = 0;
						}
						position += extra;
						break;
				}
			}
			return position;
		}

		private static void WriteBits(Span<byte> field, long value, bool little, bool signed)
		{
			for (var i = 0; i < field.Length; i++)
			{
				field[little ? i : field.Length - 1 - i] = (byte)value;
				value = signed ? value >> 8 : (long)((ulong)value >> 8);
			}
		}

		private static long ReadBits(ReadOnlySpan<byte> field, bool little, bool signed)
		{
			var size = field.Length;
			var count = Math.Min(size, sizeof(long));
			long bits = 0;
			for (var i = count - 1; i >= 0; i--)
				bits = (bits << 8) | field[little ? i : size - 1 - i];
			if (signed && size < sizeof(long))
			{
				var shift = (sizeof(long) - size) * 8;
				bits = (bits << shift) >> shift;
			}
			var extension = signed && bits < 0 ? 255 : 0;
			for (var i = count; i < size; i++)
				if (field[little ? i : size - 1 - i] != extension)
					throw Error($"{size}-byte integer does not fit into Lua Integer");
			return bits;
		}

		internal static LuaResult Unpack(string format, ReadOnlySpan<object> args)
		{
			var reader = new Reader(nameof(unpack), format);
			if (args.IsEmpty)
				throw ArgumentError(nameof(unpack), 2, "string expected, got no value");
			var data = LuaString.Bytes(Text(nameof(unpack), 2, args[0]));
			var start = args.Length < 2 || args[1] == null ? 1 : Integer(nameof(unpack), 3, args[1]);
			if (start > data.Length + 1)
				throw ArgumentError(nameof(unpack), 3, "initial position out of string");
			var position = start > 0 ? (int)start - 1 : start == 0 ? 0 : (int)Math.Max(0, data.Length + start);
			const int maxResults = 1_000_000; // Lua 5.4 LUAI_MAXSTACK, including the next position
			var values = new List<object>();
			while (reader.Next(position, out var kind, out var size, out var padding))
			{
				if (size + padding > data.Length - position)
					throw ArgumentError(nameof(unpack), 2, "data string too short");
				if (values.Count >= maxResults - 1)
					throw Error("stack overflow (too many results)");
				position += padding;
				var field = data.Slice(position, size);
				position += size;
				switch (kind)
				{
					case 'i': case 'I':
						values.Add(Lua.BoxInteger(ReadBits(field, reader.LittleEndian, kind == 'i')));
						break;
					case 'f':
						values.Add((double)BitConverter.Int32BitsToSingle((int)ReadBits(field, reader.LittleEndian, false)));
						break;
					case 'd':
						values.Add(BitConverter.Int64BitsToDouble(ReadBits(field, reader.LittleEndian, false)));
						break;
					case 'c':
						values.Add(LuaString.Decode(field));
						break;
					case 's':
						var length = (ulong)ReadBits(field, reader.LittleEndian, false);
						if (length > (ulong)(data.Length - position))
							throw ArgumentError(nameof(unpack), 2, "data string too short");
						values.Add(LuaString.Decode(data.Slice(position, (int)length)));
						position += (int)length;
						break;
					case 'z':
						var count = data[position..].IndexOf((byte)0);
						if (count < 0)
							throw ArgumentError(nameof(unpack), 2, "unfinished string for format 'z'");
						values.Add(LuaString.Decode(data.Slice(position, count)));
						position += count + 1;
						break;
				}
			}
			values.Add(position + 1);
			return new LuaResult(LuaResult.CopyMode.None, values.ToArray());
		}
	}
}
