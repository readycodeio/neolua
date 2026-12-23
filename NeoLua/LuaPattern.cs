// Pattern matching adapted from Lua 5.4.9, lstrlib.c (MIT license).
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

namespace Neo.IronLua
{
	/// <summary>Lua's match state for one subject and pattern. All offsets are zero-based.</summary>
	internal sealed class LuaPattern
	{
		private const int MaxCaptures = 32;
		private const int MaxDepth = 200;
		private const int Unfinished = -1;
		private const int Position = -2;

		// Expose one byte per index so pattern grammar constants can remain
		// character literals. gmatch keeps both buffers alive between calls.
		private readonly struct ByteView
		{
			private readonly ReadOnlyMemory<byte> data;
			internal ByteView(string value) => data = LuaString.Memory(value);
			internal int Length => data.Length;
			internal char this[int index] => (char)data.Span[index];
			internal ReadOnlySpan<byte> AsSpan(int start, int length) => data.Span.Slice(start, length);
		}

		private readonly ByteView subject;
		private readonly ByteView pattern;
		private readonly (int Start, int Length)[] captures = new (int, int)[MaxCaptures];

		internal LuaPattern(string subject, string pattern)
		{
			this.subject = new ByteView(subject);
			this.pattern = new ByteView(pattern);
		}

		internal int Length => subject.Length;

		internal ReadOnlySpan<byte> Slice(int start, int end) => subject.AsSpan(start, end - start);

		internal string Text(int start, int end) => LuaString.Decode(Slice(start, end));

		internal int CaptureCount { get; private set; }

		private static LuaRuntimeException Error(string message)
			=> new LuaRuntimeException(message, 1, true);

		internal object Capture(int index)
		{
			if ((uint)index >= CaptureCount)
				throw Error($"invalid capture index %{index + 1}");

			var (start, length) = captures[index];
			return length switch
			{
				Unfinished => throw Error("unfinished capture"),
				Position => start + 1,
				_ => Text(start, start + length)
			};
		}

		// Read one item only when the matcher reaches it. An invalid suffix can
		// remain unseen if the preceding pattern fails.
		private int ClassEnd(int p)
		{
			switch (pattern[p++])
			{
				case '%':
					if (p == pattern.Length)
						throw Error("malformed pattern (ends with '%')");
					return p + 1;
				case '[':
					if (p < pattern.Length && pattern[p] == '^')
						p++;
					do // A leading ']' belongs to the set.
					{
						if (p == pattern.Length)
							throw Error("malformed pattern (missing ']')");
						if (pattern[p++] == '%' && p < pattern.Length)
							p++;
					} while (p == pattern.Length || pattern[p] != ']');
					return p + 1;
				default:
					return p;
			}
		}

		// Lua's C locale classifies ASCII. All other bytes still
		// participate in literals, ranges and complemented classes.
		private static bool MatchClass(char c, char code)
		{
			var complement = Char.IsAsciiLetterUpper(code);
			bool matches;
			switch (complement ? (char)(code + ('a' - 'A')) : code)
			{
				case 'a': matches = Char.IsAsciiLetter(c); break;
				case 'c': matches = c < ' ' || c == '\x7f'; break;
				case 'd': matches = Char.IsAsciiDigit(c); break;
				case 'g': matches = c is >= '!' and <= '~'; break;
				case 'l': matches = Char.IsAsciiLetterLower(c); break;
				case 'p': matches = c is >= '!' and <= '~' && !Char.IsAsciiLetterOrDigit(c); break;
				case 's': matches = c is ' ' or (>= '\t' and <= '\r'); break;
				case 'u': matches = Char.IsAsciiLetterUpper(c); break;
				case 'w': matches = Char.IsAsciiLetterOrDigit(c); break;
				case 'x': matches = Char.IsAsciiHexDigit(c); break;
				case 'z': matches = c == '\0'; break;
				default: return c == code;
			}
			return matches != complement;
		}

		private bool MatchSet(char c, int p, int close)
		{
			var negate = pattern[++p] == '^';
			if (negate)
				p++;

			while (p < close)
			{
				var first = pattern[p++];
				if (first == '%')
				{
					if (MatchClass(c, pattern[p++]))
						return !negate;
				}
				else if (p + 1 < close && pattern[p] == '-')
				{
					p += 2;
					if (first <= c && c <= pattern[p - 1])
						return !negate;
				}
				else if (first == c)
					return !negate;
			}
			return negate;
		}

		private bool SingleMatch(int s, int p, int end)
		{
			if (s >= subject.Length)
				return false;

			return pattern[p] switch
			{
				'.' => true,
				'%' => MatchClass(subject[s], pattern[p + 1]),
				'[' => MatchSet(subject[s], p, end - 1),
				_ => subject[s] == pattern[p]
			};
		}

		private int Balance(int s, int p)
		{
			if (p + 1 >= pattern.Length)
				throw Error("malformed pattern (missing arguments to '%b')");
			var open = pattern[p];
			var close = pattern[p + 1];
			if (s == subject.Length || subject[s] != open)
				return -1;

			var level = 1;
			while (++s < subject.Length)
			{
				if (subject[s] == close)
				{
					if (--level == 0)
						return s + 1;
				}
				else if (subject[s] == open)
					level++;
			}
			return -1;
		}

		private int MatchCapture(int s, int index)
		{
			if ((uint)index >= CaptureCount || captures[index].Length == Unfinished)
				throw Error($"invalid capture index %{index + 1}");

			var (start, length) = captures[index];
			if (length == Position || length > subject.Length - s)
				return -1;
			return subject.AsSpan(s, length).SequenceEqual(subject.AsSpan(start, length)) ? s + length : -1;
		}

		/// <summary>Try one exact start and return the exclusive end, or -1 on failure.</summary>
		internal int Match(int start, int patternStart = 0)
		{
			CaptureCount = 0;
			return Match(start, patternStart, MaxDepth);
		}

		// Like lstrlib.c, loop for tail calls. Only captures and backtracking
		// consume depth. Restore any capture changes when a branch fails.
		private int Match(int s, int p, int depth)
		{
			if (depth == 0)
				throw Error("pattern too complex");
			depth--;

			while (p < pattern.Length)
			{
				switch (pattern[p])
				{
					case '(':
					{
						if (CaptureCount == MaxCaptures)
							throw Error("too many captures");
						var position = p + 1 < pattern.Length && pattern[p + 1] == ')';
						captures[CaptureCount++] = (s, position ? Position : Unfinished);
						var result = Match(s, p + (position ? 2 : 1), depth);
						if (result < 0)
							CaptureCount--;
						return result;
					}
					case ')':
					{
						var index = CaptureCount - 1;
						while (index >= 0 && captures[index].Length != Unfinished)
							index--;
						if (index < 0)
							throw Error("invalid pattern capture");
						captures[index].Length = s - captures[index].Start;
						var result = Match(s, p + 1, depth);
						if (result < 0)
							captures[index].Length = Unfinished;
						return result;
					}
					case '$' when p + 1 == pattern.Length:
						return s == subject.Length ? s : -1;
					case '%' when p + 1 < pattern.Length:
						switch (pattern[p + 1])
						{
							case 'b':
								s = Balance(s, p + 2);
								if (s < 0)
									return -1;
								p += 4;
								continue;
							case 'f':
							{
								p += 2;
								if (p == pattern.Length || pattern[p] != '[')
									throw Error("missing '[' after '%f' in pattern");
								var close = ClassEnd(p) - 1;
								var previous = s == 0 ? '\0' : subject[s - 1];
								var current = s == subject.Length ? '\0' : subject[s];
								if (MatchSet(previous, p, close) || !MatchSet(current, p, close))
									return -1;
								p = close + 1;
								continue;
							}
							case >= '0' and <= '9':
								s = MatchCapture(s, pattern[p + 1] - '1');
								if (s < 0)
									return -1;
								p += 2;
								continue;
						}
						break;
				}

				var end = ClassEnd(p);
				var suffix = end < pattern.Length ? pattern[end] : '\0';
				if (!SingleMatch(s, p, end))
				{
					if (suffix is not ('*' or '?' or '-'))
						return -1;
					p = end + 1;
					continue;
				}

				switch (suffix)
				{
					case '?':
					{
						var result = Match(s + 1, end + 1, depth);
						if (result >= 0)
							return result;
						p = end + 1;
						break;
					}
					case '+':
					case '*':
					{
						var minimum = suffix == '+' ? s + 1 : s;
						while (SingleMatch(++s, p, end)) { }
						for (; s >= minimum; s--)
						{
							var result = Match(s, end + 1, depth);
							if (result >= 0)
								return result;
						}
						return -1;
					}
					case '-':
						do
						{
							var result = Match(s, end + 1, depth);
							if (result >= 0)
								return result;
						} while (SingleMatch(s++, p, end));
						return -1;
					default:
						s++;
						p = end;
						break;
				}
			}
			return s;
		}
	}
}
