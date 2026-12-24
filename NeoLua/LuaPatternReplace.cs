// Based on str_gsub, add_value and add_s in Lua 5.4.9's lstrlib.c.
// See LuaPattern.cs for the Lua.org, PUC-Rio copyright and permission notice.

using System;
using System.Buffers;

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
			var max = limit ?? matcher.Length + 1;
			var replacementBytes = template == null ? default : LuaString.Bytes(template);
			var count = 0;
			var start = 0;
			var lastEnd = -1;
			var copied = 0;
			ArrayBufferWriter<byte> output = null;
			LuaTable calls = null;
			while (count < max)
			{
				var end = matcher.Match(start, anchored ? 1 : 0);
				if (end >= 0 && end != lastEnd)
				{
					count++;
					var text = template ?? ReplacementValue(matcher, start, end, replacement, ref calls);
					// Defer copying unchanged regions, including matches kept by nil or false.
					if (text != null)
					{
						output ??= new ArrayBufferWriter<byte>();
						output.Write(matcher.Slice(copied, start));
						if (template == null)
							output.Write(LuaString.Bytes(text));
						else
							AppendTemplate(output, replacementBytes, matcher, start, end);
						copied = end;
					}
					start = lastEnd = end;
				}
				else if (start < matcher.Length)
					start++;
				else
					break;
				if (anchored)
					break;
			}
			if (output == null)
				return new LuaResult(subject, count);

			// A replacement and an unchanged region can form a single UTF-8 character.
			output.Write(matcher.Slice(copied, matcher.Length));
			return new LuaResult(LuaString.Decode(output.WrittenSpan), count);
		}

		private static string ReplacementValue(LuaPattern matcher, int start, int end, object replacement, ref LuaTable calls)
		{
			object value;
			if (replacement is LuaTable table)
				value = table.GetValue(matcher.CaptureCount == 0 ? matcher.Text(start, end) : matcher.Capture(0));
			else
			{
				// Reuse a direct invocation site for all matches, including callbacks
				// with more captures than a standard Func delegate can accept.
				calls ??= new LuaTable();
				var args = new object[Math.Max(matcher.CaptureCount, 1)];
				if (matcher.CaptureCount == 0)
					args[0] = matcher.Text(start, end);
				for (var i = 0; i < matcher.CaptureCount; i++)
				{
					var capture = matcher.Capture(i);
					args[i] = capture is int position ? new LuaInteger(position) : capture;
				}
				value = calls.InvokeDirect(replacement, args)[0];
			}
			if (value is null or false)
				return null;
			return LuaTable.ConcatString(value)
				?? throw new LuaRuntimeException($"invalid replacement value (a {LuaGlobal.LuaTypeTest(value)})", 1, true);
		}

		private static void AppendTemplate(ArrayBufferWriter<byte> output, ReadOnlySpan<byte> template, LuaPattern matcher, int start, int end)
		{
			while (!template.IsEmpty)
			{
				var i = template.IndexOf((byte)'%');
				if (i < 0)
				{
					output.Write(template);
					break;
				}
				output.Write(template[..i]);
				var code = i + 1 < template.Length ? (char)template[i + 1] : '\0';
				if (code == '%')
					output.Write(template.Slice(i, 1));
				else if (code == '0' || code == '1' && matcher.CaptureCount == 0)
					output.Write(matcher.Slice(start, end));
				else if (char.IsAsciiDigit(code))
					output.Write(LuaString.Bytes(LuaTable.ConcatString(matcher.Capture(code - '1'))));
				else
					throw new LuaRuntimeException("invalid use of '%' in replacement string", 1, true);
				template = template[(i + 2)..];
			}
		}
	}
}
