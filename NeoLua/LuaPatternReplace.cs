// Based on str_gsub, add_value and add_s in Lua 5.4.9's lstrlib.c.
// See LuaPattern.cs for the Lua.org, PUC-Rio copyright and permission notice.

using System;
using System.Text;

namespace Neo.IronLua
{
	internal static class LuaPatternReplace
	{
		private static LuaRuntimeException ArgumentError(int index, string reason, bool method = false)
			=> new LuaRuntimeException(method
				? $"bad argument #{index - 1} to 'gsub' ({reason})"
				: $"bad argument #{index} to 'string.gsub' ({reason})", 1, true);

		private static string StringArgument(object[] args, int index, bool method)
		{
			if (index > args.Length)
				throw ArgumentError(index, "string expected, got no value", method);
			var value = args[index - 1];
			return LuaTable.ConcatString(value)
				?? throw ArgumentError(index, $"string expected, got {LuaGlobal.LuaTypeTest(value)}", method);
		}

		private static int Limit(object value, bool method)
		{
			var number = value;
			if (value is string text)
			{
				// Lua's number grammar excludes the runtime's binary and octal extensions.
				var digits = text.AsSpan().TrimStart();
				if (!digits.IsEmpty && digits[0] is '-' or '+')
					digits = digits[1..];
				number = digits.StartsWith("0b", StringComparison.OrdinalIgnoreCase) ||
					digits.StartsWith("0o", StringComparison.OrdinalIgnoreCase)
					? null : Lua.RtParseLuaNumber(text, true);
			}
			if (number == null || !LuaEmit.IsLuaNumber(number.GetType()))
				throw ArgumentError(4, $"number expected, got {LuaGlobal.LuaTypeTest(value)}", method);
			if (number is ulong u && u > long.MaxValue || LuaLibraryMath.tointeger(number) is not object integer)
				throw ArgumentError(4, "number has no integer representation", method);

			// A CLR string has fewer than int.MaxValue + 1 possible match positions.
			return (int)Math.Clamp(Convert.ToInt64(integer), 0, int.MaxValue);
		}

		internal static LuaResult FromLua([LuaArgumentList] params object[] args)
			=> FromArgs(args, false);

		internal static LuaResult FromMethod([LuaArgumentList] params object[] args)
			=> FromArgs(args, true);

		private static LuaResult FromArgs(object[] args, bool method)
		{
			var subject = StringArgument(args, 1, method);
			var pattern = StringArgument(args, 2, method);
			if (args.Length < 3)
				throw ArgumentError(3, "string/function/table expected, got no value", method);
			int? limit = args.Length > 3 && args[3] != null ? Limit(args[3], method) : null;
			return LuaLibraryString.__TranslateRegEx
				? Replace(subject, pattern, args[2], limit, method)
				: LuaLibraryString.gsub(subject, pattern, args[2], limit);
		}

		internal static LuaResult Replace(string subject, string pattern, object replacement, int? limit, bool method = false)
		{
			if (subject == null)
				throw ArgumentError(1, "string expected, got nil");
			if (pattern == null)
				throw ArgumentError(2, "string expected, got nil");

			var template = LuaTable.ConcatString(replacement);
			if (template == null && replacement is not (LuaTable or Delegate or ILuaMethod))
				throw ArgumentError(3, $"string/function/table expected, got {LuaGlobal.LuaTypeTest(replacement)}", method);

			var matcher = new LuaPattern(subject, pattern);
			var anchored = pattern.StartsWith('^');
			var max = limit ?? subject.Length + 1;
			var count = 0;
			var start = 0;
			var lastEnd = -1;
			var copied = 0;
			StringBuilder output = null;
			LuaTable calls = null;
			while (count < max)
			{
				var end = matcher.Match(start, anchored ? 1 : 0);
				if (end >= 0 && end != lastEnd)
				{
					count++;
					var text = template ?? ReplacementValue(matcher, subject, start, end, replacement, ref calls);
					// Defer copying unchanged regions, including matches kept by nil or false.
					if (text != null)
					{
						output ??= new StringBuilder();
						output.Append(subject, copied, start - copied);
						if (template == null)
							output.Append(text);
						else
							AppendTemplate(output, template, matcher, subject, start, end);
						copied = end;
					}
					start = lastEnd = end;
				}
				else if (start < subject.Length)
					start++;
				else
					break;
				if (anchored)
					break;
			}
			return new LuaResult(output?.Append(subject, copied, subject.Length - copied).ToString() ?? subject, count);
		}

		private static string ReplacementValue(LuaPattern matcher, string subject, int start, int end, object replacement, ref LuaTable calls)
		{
			object value;
			if (replacement is LuaTable table)
				value = table.GetValue(matcher.CaptureCount == 0 ? subject[start..end] : matcher.Capture(0));
			else
			{
				// Reuse a direct invocation site for all matches, including callbacks
				// with more captures than a standard Func delegate can accept.
				calls ??= new LuaTable();
				var args = new object[Math.Max(matcher.CaptureCount, 1)];
				if (matcher.CaptureCount == 0)
					args[0] = subject[start..end];
				for (var i = 0; i < matcher.CaptureCount; i++)
					args[i] = matcher.Capture(i);
				value = calls.InvokeDirect(replacement, args)[0];
			}
			if (value is null or false)
				return null;
			return LuaTable.ConcatString(value)
				?? throw new LuaRuntimeException($"invalid replacement value (a {LuaGlobal.LuaTypeTest(value)})", 1, true);
		}

		private static void AppendTemplate(StringBuilder output, string template, LuaPattern matcher, string subject, int start, int end)
		{
			var offset = 0;
			for (var i = template.IndexOf('%'); i >= 0; i = template.IndexOf('%', offset))
			{
				output.Append(template, offset, i - offset);
				var code = ++i < template.Length ? template[i] : '\0';
				if (code == '%')
					output.Append('%');
				else if (code == '0' || code == '1' && matcher.CaptureCount == 0)
					output.Append(subject, start, end - start);
				else if (char.IsAsciiDigit(code))
					output.Append(LuaTable.ConcatString(matcher.Capture(code - '1')));
				else
					throw new LuaRuntimeException("invalid use of '%' in replacement string", 1, true);
				offset = i + 1;
			}
			output.Append(template, offset, template.Length - offset);
		}
	}
}
