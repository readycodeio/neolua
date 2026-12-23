using System;
using System.Globalization;
using System.Text;

namespace Neo.IronLua
{
	internal static class LuaStringFormat
	{
		private const string FloatFlags = "-+#0 ";

		private static LuaRuntimeException ArgumentError(int argument, string reason)
			=> new LuaRuntimeException($"bad argument #{argument} to 'string.format' ({reason})", 1, true);

		internal static string FromLua([LuaArgumentList] params object[] args)
		{
			if (args.Length == 0)
				throw ArgumentError(1, "string expected, got no value");
			var format = args[0] switch
			{
				string text => text,
				object number when LuaEmit.IsLuaNumber(number.GetType()) => LuaGlobal.LuaToString(number),
				_ => throw ArgumentError(1, $"string expected, got {LuaGlobal.LuaTypeTest(args[0])}")
			};
			return Format(format, args.AsSpan(1));
		}

		internal static string Format(string format, ReadOnlySpan<object> args)
		{
			if (format == null)
				throw ArgumentError(1, "string expected, got nil");

			var result = new StringBuilder(format.Length);
			var next = 0;
			for (var i = 0; i < format.Length; i++)
			{
				if (format[i] != '%')
					result.Append(format[i]);
				else if (i + 1 < format.Length && format[i + 1] == '%')
				{
					result.Append('%');
					i++;
				}
				else
				{
					var argument = next + 2;
					if (next == args.Length)
						throw ArgumentError(argument, "no value");

					// Lua 5.4 getformat accepts up to 20 modifier characters before the conversion.
					var start = i++;
					while (i < format.Length && (FloatFlags.Contains(format[i]) || char.IsAsciiDigit(format[i]) || format[i] == '.'))
					{
						if (i - start > 20)
							throw new LuaRuntimeException("invalid format (too long)", 1, true);
						i++;
					}
					if (i == format.Length || format[i] == '\0')
						throw new LuaRuntimeException($"invalid conversion '{format[start..i]}' to 'format'", 1, true);
					if (!char.IsAscii(format[i]))
						throw new LuaRuntimeException($"invalid conversion '{format[start..i]}{LuaString.OptionByte(format, i)}' to 'format'", 1, true);
					result.Append(ConvertItem(format[start..(i + 1)], args[next++], argument));
				}
			}
			return LuaString.Canonicalize(result.ToString());
		}

		private static string ConvertItem(string form, object value, int argument)
		{
			var conversion = form[^1];
			switch (conversion)
			{
				case 'q':
					if (form.Length != 2)
						throw new LuaRuntimeException("specifier '%q' cannot have modifiers", 1, true);
					return LuaFormatNumbers.Quote(value, argument);
				case 's':
				{
					var text = LuaGlobal.LuaToString(value);
					if (form.Length == 2)
						return text;
					if (text.Contains('\0'))
						throw ArgumentError(argument, "string contains zeros");
					var (flags, width, precision) = Parse(form, "-");
					var length = LuaString.Length(text);
					if (precision >= 0 && precision < length)
					{
						text = LuaString.Decode(LuaString.Bytes(text)[..precision]);
						length = precision;
					}
					if (width <= length)
						return text;
					var padding = new string(' ', width - length);
					return flags.Contains('-') ? text + padding : padding + text;
				}
				case 'c' or 'p':
				{
					var (flags, width, _) = Parse(form, "-");
					var text = conversion == 'c'
						? LuaString.EscapeByte((byte)Integer(value, argument)).ToString()
						: value is null or bool || LuaEmit.IsLuaNumber(value.GetType())
							? "(null)" : LuaGlobal.LuaObjectId(value);
					return flags.Contains('-') ? text.PadRight(width) : text.PadLeft(width);
				}
				case 'd' or 'i' or 'u' or 'o' or 'x' or 'X':
				{
					var number = Integer(value, argument);
					var allowed = conversion switch { 'd' or 'i' => "-+0 ", 'u' => "-0", _ => "-#0" };
					var (flags, width, precision) = Parse(form, allowed);
					return FormatInteger(number, conversion, flags, width, precision);
				}
				// Lua checks the form first for hexadecimal floats, the number first for decimal floats.
				case 'a' or 'A':
				{
					var (flags, width, precision) = Parse(form, FloatFlags);
					return LuaFormatNumbers.Float(Convert.ToDouble(Number(value, argument)), conversion, flags, width, precision);
				}
				case 'e' or 'E' or 'f' or 'g' or 'G':
				{
					var number = Convert.ToDouble(Number(value, argument));
					var (flags, width, precision) = Parse(form, FloatFlags);
					return LuaFormatNumbers.Float(number, conversion, flags, width, precision);
				}
				default:
					throw new LuaRuntimeException($"invalid conversion '{form}' to 'format'", 1, true);
			}
		}

		private static (string flags, int width, int precision) Parse(string form, string allowed)
		{
			var i = 1;
			while (allowed.Contains(form[i]))
				i++;
			var flags = form[1..i];
			var width = form[i] == '0' ? 0 : ReadDigits(form, ref i);
			var precision = -1;
			if (form[i] == '.' && form[^1] is not ('c' or 'p'))
			{
				i++;
				precision = ReadDigits(form, ref i);
			}
			if (i != form.Length - 1)
				throw new LuaRuntimeException($"invalid conversion specification: '{form}'", 1, true);
			return (flags, width, precision);
		}

		private static int ReadDigits(string form, ref int i)
		{
			var result = 0;
			for (var n = 0; n < 2 && char.IsAsciiDigit(form[i]); n++)
				result = result * 10 + (form[i++] - '0');
			return result;
		}

		private static object Number(object value, int argument)
		{
			var number = value is string text ? Lua.RtParseLuaNumber(text, true) : value;
			if (number == null || !LuaEmit.IsLuaNumber(number.GetType()))
				throw ArgumentError(argument, $"number expected, got {LuaGlobal.LuaTypeTest(value)}");
			return number;
		}

		private static long Integer(object value, int argument)
		{
			var number = Number(value, argument);
			if (number is double or float && !LuaEmit.IsExactInteger(Convert.ToDouble(number)) ||
				number is ulong u && u > long.MaxValue)
				throw ArgumentError(argument, "number has no integer representation");
			return Convert.ToInt64(number);
		}

		private static string FormatInteger(long value, char conversion, string flags, int width, int precision)
		{
			var prefix = "";
			var magnitude = unchecked((ulong)value);
			if (conversion is 'd' or 'i')
			{
				prefix = value < 0 ? "-" : flags.Contains('+') ? "+" : flags.Contains(' ') ? " " : "";
				if (value < 0)
					magnitude = unchecked((ulong)-value);
			}
			else if (conversion is 'x' or 'X' && flags.Contains('#') && value != 0)
				prefix = "0" + conversion;

			var digits = conversion switch
			{
				'o' => Convert.ToString(value, 8),
				'x' or 'X' => magnitude.ToString(conversion.ToString(), CultureInfo.InvariantCulture),
				_ => magnitude.ToString(CultureInfo.InvariantCulture)
			};
			if (precision == 0 && value == 0)
				digits = "";

			var left = flags.Contains('-');
			if (!left && flags.Contains('0') && precision < 0)
				precision = width - prefix.Length;
			if (conversion == 'o' && flags.Contains('#') && !digits.StartsWith('0'))
				precision = Math.Max(precision, digits.Length + 1);
			var text = prefix + digits.PadLeft(Math.Max(0, precision), '0');
			return left ? text.PadRight(width) : text.PadLeft(width);
		}
	}
}
