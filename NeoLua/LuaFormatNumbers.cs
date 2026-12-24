using System;
using System.Globalization;
using System.Text;

namespace Neo.IronLua
{
	internal static class LuaFormatNumbers
	{
		internal static string Float(double value, char conversion, string flags, int width, int precision)
		{
			var prefix = double.IsNegative(value) ? "-" : flags.Contains('+') ? "+" : flags.Contains(' ') ? " " : "";
			var alternate = flags.Contains('#');
			string digits;
			if (!double.IsFinite(value))
			{
				digits = double.IsNaN(value) ? "nan" : "inf";
				if (char.IsUpper(conversion))
					digits = digits.ToUpperInvariant();
			}
			else if (conversion is 'a' or 'A')
			{
				var upper = conversion == 'A';
				prefix += upper ? "0X" : "0x";
				digits = Hexadecimal(Math.Abs(value), upper, precision, alternate);
			}
			else
				digits = DecimalDigits(Math.Abs(value), conversion, precision < 0 ? 6 : precision, alternate);

			if (flags.Contains('-'))
				return (prefix + digits).PadRight(width);
			if (flags.Contains('0') && double.IsFinite(value) && width > prefix.Length)
				return prefix + digits.PadLeft(width - prefix.Length, '0');
			return (prefix + digits).PadLeft(width);
		}

		private static string DecimalDigits(double value, char conversion, int precision, bool alternate)
		{
			var general = conversion is 'g' or 'G';
			if (general && precision == 0)
				precision = 1;

			var format = conversion + precision.ToString(CultureInfo.InvariantCulture);
			var digits = value.ToString(format, CultureInfo.InvariantCulture);
			var exponent = digits.IndexOf(char.IsUpper(conversion) ? 'E' : 'e');
			// .NET's E format always has three exponent digits. Lua needs at least two.
			if (exponent >= 0 && digits.Length - exponent == 5 && digits[exponent + 2] == '0')
				digits = digits.Remove(exponent + 2, 1);
			if (!alternate)
				return digits;

			var end = exponent < 0 ? digits.Length : exponent;
			var mantissa = digits.Substring(0, end);
			if (!mantissa.Contains('.'))
				mantissa += ".";
			if (general)
			{
				// G strips trailing zeros. Only digits from the first nonzero count
				// toward the precision, except that zero itself counts as one.
				int significant = 0;
				foreach (var ch in mantissa)
					if (ch != '.' && (significant > 0 || ch != '0'))
						significant++;
				mantissa += new string('0', precision - Math.Max(1, significant));
			}
			return mantissa + digits.Substring(end);
		}

		private static string Hexadecimal(double value, bool upper, int precision, bool alternate)
		{
			// Normalize even subnormal values. A double has exactly 13 hex
			// digits after the leading bit. Scaling by powers of two is exact.
			int exponent = value == 0 ? 0 : Math.ILogB(value);
			int places = precision < 0 ? 13 : Math.Min(precision, 13);
			long rounded = (long)Math.Round(Math.ScaleB(value, 4 * places - exponent));
			var digits = rounded.ToString(upper ? "X" : "x", CultureInfo.InvariantCulture).PadLeft(places + 1, '0');
			var fraction = digits.Substring(1);
			fraction = precision < 0 ? fraction.TrimEnd('0') : fraction.PadRight(precision, '0');
			var point = alternate || fraction.Length != 0 ? "." : "";
			return digits[0] + point + fraction + (upper ? "P" : "p")
				+ (exponent < 0 ? "" : "+") + exponent.ToString(CultureInfo.InvariantCulture);
		}

		internal static string Quote(object value, int argument)
		{
			switch (value)
			{
				case null:
					return "nil";
				case bool b:
					return b ? "true" : "false";
				case string text:
					return QuoteString(text);
				case LuaInteger { Value: long.MinValue }:
				case long.MinValue:
					return "0x8000000000000000";
				case LuaInteger or int or long or byte or sbyte or short or ushort or uint or ulong:
					return Convert.ToString(value, CultureInfo.InvariantCulture);
				case float or double or decimal:
					var number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
					if (double.IsNaN(number))
						return "(0/0)";
					if (double.IsInfinity(number))
						return number < 0 ? "-1e9999" : "1e9999";
					return Float(number, 'a', "", 0, -1);
				default:
					throw new LuaRuntimeException($"bad argument #{argument} to 'string.format' (value has no literal form)", 1, true);
			}
		}

		private static string QuoteString(string text)
		{
			var result = new StringBuilder(text.Length + 2).Append('"');
			for (int i = 0; i < text.Length; i++)
			{
				char c = text[i];
				if (c is '"' or '\\' or '\n')
					result.Append('\\').Append(c);
				else if (c < ' ' || c == '\x7f')
				{
					// Prevent a following ASCII digit from extending the decimal escape.
					bool pad = i + 1 < text.Length && char.IsAsciiDigit(text[i + 1]);
					result.Append('\\').Append(((int)c).ToString(pad ? "D3" : "D", CultureInfo.InvariantCulture));
				}
				else
					result.Append(c);
			}
			return result.Append('"').ToString();
		}
	}
}
