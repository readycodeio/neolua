// Based on str_gsub, add_value and add_s in Lua 5.4.9's lstrlib.c.
// See LuaPattern.cs for the Lua.org, PUC-Rio copyright and permission notice.

using System;
using System.Text;

namespace Neo.IronLua
{
	internal static class LuaPatternReplace
	{
		private static LuaRuntimeException ArgumentError(int index, string reason, bool method = false)
			=> LuaPatternFunctions.ArgumentError(nameof(LuaLibraryString.gsub), method, index, reason);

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
