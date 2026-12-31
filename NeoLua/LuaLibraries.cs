#region -- copyright --
//
// Licensed to the Apache Software Foundation (ASF) under one
// or more contributor license agreements.  See the NOTICE file
// distributed with this work for additional information
// regarding copyright ownership.  The ASF licenses this file
// to you under the Apache License, Version 2.0 (the
// "License"); you may not use this file except in compliance
// with the License.  You may obtain a copy of the License at
// 
//   http://www.apache.org/licenses/LICENSE-2.0
// 
// Unless required by applicable law or agreed to in writing,
// software distributed under the License is distributed on an
// "AS IS" BASIS, WITHOUT WARRANTIES OR CONDITIONS OF ANY
// KIND, either express or implied.  See the License for the
// specific language governing permissions and limitations
// under the License.
//
#endregion
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Dynamic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

#pragma warning disable IDE1006 // Naming Styles

namespace Neo.IronLua
{
	#region -- String Manipulation ----------------------------------------------------

	/// <summary>Reimplements methods of the string package.</summary>
	public static class LuaLibraryString
	{
		private static bool translateRegEx = true;

		private static ReadOnlySpan<byte> ByteRange(string s, int i, int j)
		{
			var bytes = LuaString.Bytes(s);
			var start = i < 0 ? Math.Max(0, bytes.Length + i) : Math.Max(0, i - 1);
			var end = j < 0 ? bytes.Length + j + 1 : Math.Min(bytes.Length, j);
			return start >= end ? ReadOnlySpan<byte>.Empty : bytes[start..end];
		}

		/// <summary>Implamentation of http://www.lua.org/manual/5.3/manual.html#pdf-string.byte </summary>
		/// <param name="s"></param>
		/// <param name="i"></param>
		/// <param name="j"></param>
		/// <returns></returns>
		public static LuaResult @byte(this string s, int? i = null, int? j = null)
		{
			if (String.IsNullOrEmpty(s))
				return LuaResult.Empty;

			var bytes = ByteRange(s, i ?? 1, j ?? i ?? 1);
			if (bytes.IsEmpty)
				return LuaResult.Empty;

			var r = new object[bytes.Length];
			for (var a = 0; a < bytes.Length; a++)
				r[a] = (int)bytes[a];

			return r;
		} // func byte

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-string.char </summary>
		/// <param name="chars"></param>
		/// <returns></returns>
		public static string @char(params int[] chars)
		{
			if (chars == null)
				return String.Empty;

			Span<byte> bytes = chars.Length <= 256 ? stackalloc byte[chars.Length] : new byte[chars.Length];
			for (int i = 0; i < chars.Length; i++)
				bytes[i] = CheckedByte(chars[i], i + 1);

			return LuaString.Decode(bytes);
		} // func char

		private static LuaRuntimeException CharArgumentError(int position, string reason)
			=> new LuaRuntimeException($"bad argument #{position} to 'string.char' ({reason})", 1, true);

		private static byte CheckedByte(long value, int position)
			=> value is >= 0 and <= 255 ? (byte)value : throw CharArgumentError(position, "value out of range");

		internal static string LuaChar([LuaArgumentList] params object[] args)
		{
			Span<byte> bytes = args.Length <= 256 ? stackalloc byte[args.Length] : new byte[args.Length];
			for (var i = 0; i < args.Length; i++)
			{
				var number = args[i] is string text ? Lua.RtParseLuaNumber(text, true) : args[i];
				if (number == null || !LuaEmit.IsLuaNumber(number.GetType()))
					throw CharArgumentError(i + 1, $"number expected, got {LuaGlobal.LuaTypeTest(args[i])}");
				if (number is double or float && !LuaEmit.IsExactInteger(Convert.ToDouble(number)) ||
					number is ulong u && u > long.MaxValue)
					throw CharArgumentError(i + 1, "number has no integer representation");
				bytes[i] = CheckedByte(Convert.ToInt64(number), i + 1);
			}
			return LuaString.Decode(bytes);
		}


		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-string.find </summary>
		/// <param name="s"></param>
		/// <param name="pattern"></param>
		/// <param name="init"></param>
		/// <param name="plain"></param>
		/// <returns></returns>
		public static LuaResult find(this string s, string pattern, int init = 1, bool plain = false)
		{
			if (s == null || pattern == null)
				return LuaResult.Empty;

			if (translateRegEx)
			{
				// A lone ')' is literal for find. Plain search may also start
				// inside a UTF-8 sequence, including on an escaped byte.
				if (!plain && pattern.AsSpan().IndexOfAny("^$*+?.([%-") >= 0)
					return Search(s, pattern, init, find: true);

				var bytes = LuaString.Bytes(s);
				var needle = LuaString.Bytes(pattern);
				var offset = SearchStart(bytes.Length, init);
				var found = offset > bytes.Length ? -1 : bytes[offset..].IndexOf(needle);
				return found < 0 ? new LuaResult((object)null) : new LuaResult(offset + found + 1, offset + found + needle.Length);
			}

			var start = SearchStart(s.Length, init);
			if (plain)
			{
				var index = start > s.Length ? -1 : s.IndexOf(pattern, start, StringComparison.Ordinal);
				return index == -1 ? new LuaResult((object)null) : new LuaResult(index + 1, index + pattern.Length);
			}

			if (s.Length == 0)
				return pattern.Length == 0 && start == 0 ? new LuaResult(1) : LuaResult.Empty;
			if (pattern.Length == 0)
				return LuaResult.Empty;

			var m = new Regex(pattern).Match(s, start);
			if (!m.Success)
				return LuaResult.Empty;

			var result = new object[m.Groups.Count + 1];
			result[0] = m.Index + 1;
			result[1] = m.Index + m.Length;
			for (var i = 1; i < m.Groups.Count; i++)
				result[i + 1] = m.Groups[i].Value;
			return result;
		} // func find

		private static int SearchStart(int length, int init)
			=> init < 0 ? Math.Max(0, length + init) : Math.Max(0, init - 1);

		private static LuaResult Search(string s, string pattern, int init, bool find)
		{
			var matcher = new LuaPattern(s, pattern);
			var start = SearchStart(matcher.Length, init);
			var anchor = pattern.StartsWith('^');
			for (; start <= matcher.Length; start++)
			{
				var end = matcher.Match(start, anchor ? 1 : 0);
				if (end >= 0)
					return PatternResult(matcher, start, end, find);
				if (anchor)
					break;
			}
			return new LuaResult((object)null);
		}

		private static LuaResult PatternResult(LuaPattern matcher, int start, int end, bool find)
		{
			if (!find && matcher.CaptureCount == 0)
				return new LuaResult(matcher.Text(start, end));

			var offset = find ? 2 : 0;
			var result = new object[offset + matcher.CaptureCount];
			if (find)
			{
				result[0] = start + 1;
				result[1] = end;
			}
			for (var i = 0; i < matcher.CaptureCount; i++)
				result[offset + i] = matcher.Capture(i);
			return result;
		}

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-string.format </summary>
		/// <param name="formatstring"></param>
		/// <param name="args"></param>
		/// <returns></returns>
		public static string format(this string formatstring, [LuaArgumentList] params object[] args)
			=> LuaStringFormat.Format(formatstring, args);

		private static LuaResult MatchEnum(object s, object current)
		{
			var e = (System.Collections.IEnumerator)s;

			// return value
			if (e.MoveNext())
			{
				var m = (Match)e.Current;
				return MatchResult(m);
			}
			else
				return LuaResult.Empty;
		} // func matchEnum

		/// <summary>Iterate matches from the first position.</summary>
		public static LuaResult gmatch(this string s, string pattern)
			=> gmatch(s, pattern, 1);

		/// <summary>Implementation of http://www.lua.org/manual/5.4/manual.html#pdf-string.gmatch </summary>
		/// <param name="s"></param>
		/// <param name="pattern"></param>
		/// <param name="init"></param>
		/// <returns></returns>
		public static LuaResult gmatch(this string s, string pattern, int init)
			=> MatchIterator(s, pattern, init, false);

		internal static LuaResult MatchIterator(string s, string pattern, int init, bool forLua)
		{
			if (!translateRegEx)
			{
				var e = String.IsNullOrEmpty(s) || String.IsNullOrEmpty(pattern)
					? Enumerable.Empty<object>().GetEnumerator()
					: Regex.Matches(s, pattern).GetEnumerator();
				return new LuaResult(new Func<object, object, LuaResult>(MatchEnum), e, e);
			}

			if (s == null || pattern == null)
				return LuaResult.Empty;
			var matcher = new LuaPattern(s, pattern);
			var start = SearchStart(matcher.Length, init);
			var lastEnd = -1;

			LuaResult Next(object state, object control)
			{
				for (; start <= matcher.Length; start++)
				{
					// gmatch treats '^' literally and excludes an empty match
					// exactly at the end of the preceding match.
					var end = matcher.Match(start);
					if (end >= 0 && end != lastEnd)
					{
						var from = start;
						start = lastEnd = end;
						var match = PatternResult(matcher, from, end, find: false);
						return forLua ? match.WithLuaIntegers() : match;
					}
				}
				return LuaResult.Empty;
			}

			return new LuaResult(new Func<object, object, LuaResult>(Next));
		} // func gmatch

		#region -- class GSubMatchEvaluator -------------------------------------------

		#region -- class GSubMatchEvaluator -------------------------------------------

		private abstract class GSubMatchEvaluator
		{
			private int matchCount = 0;

			public string MatchEvaluator(Match m)
			{
				matchCount++;
				return MatchEvaluatorImpl(m);
			} // func MatchEvaluator

			protected abstract string MatchEvaluatorImpl(Match m);

			public int MatchCount => matchCount;
		} // class GSubMatchEvaluator

		#endregion

		#region -- class GSubLuaTableMatchEvaluator -----------------------------------

		private sealed class GSubLuaTableMatchEvaluator : GSubMatchEvaluator
		{
			private readonly LuaTable t;
			private readonly bool ignoreCase;

			public GSubLuaTableMatchEvaluator(LuaTable t)
			{
				this.t = t ?? throw new ArgumentNullException(nameof(t));
				ignoreCase = (bool)Lua.RtConvertValue(t.GetMemberValue("__IgnoreCase"), typeof(bool));
			} // ctor

			protected override string MatchEvaluatorImpl(Match m)
				=> (string)Lua.RtConvertValue(t.GetMemberValue(m.Groups[1].Value, ignoreCase), typeof(string));
		} // class GSubLuaTableMatchEvaluator

		#endregion

		#region -- class GSubFunctionMatchEvaluator -----------------------------------

		private sealed class GSubFunctionMatchEvaluator : GSubMatchEvaluator
		{
			private CallSite callSite = null;
			private readonly object funcCall;

			public GSubFunctionMatchEvaluator(object funcCall)
			{
				this.funcCall = funcCall ?? throw new ArgumentNullException(nameof(funcCall));
			} // ctor

			private void UpdateCallSite(CallInfo callInfo, CallSite callSite)
			{
				this.callSite = callSite;
			} // proc UpdateCallSite

			protected override string MatchEvaluatorImpl(Match m)
			{
				var args = new string[m.Groups.Count - 1];
				for (var i = 1; i < m.Groups.Count; i++)
					args[i - 1] = m.Groups[i].Value;

				return (string)Lua.RtConvertValue(Lua.RtInvokeSite(callSite, callInfo => new Lua.LuaInvokeBinder(null, callInfo), UpdateCallSite, funcCall, args), typeof(string));
			} // func MatchEvaluator
		} // class GSubLuaTableMatchEvaluator

		#endregion

		#region -- class GSubStringMatchEvaluator -------------------------------------

		private sealed class GSubStringMatchEvaluator : GSubMatchEvaluator
		{
			private readonly object[] replaces;

			public GSubStringMatchEvaluator(string repl)
			{
				var lst = new List<object>();
				var i = 0;
				var ofs = 0;

				while (i < repl.Length)
				{
					if (repl[i] == '%')
					{
						if (++i >= repl.Length)
							break;

						if (repl[i] == '%') // Parse a number (0-9)
						{
							Add(lst, repl, ofs, i);
							ofs = i + 1;
						}
						else if (repl[i] >= '0' && repl[i] <= '9') // Add what we find until now
						{
							Add(lst, repl, ofs, i - 1);
							lst.Add(repl[i] - '0');
							ofs = i + 1;
						}
					}

					i++;
				}

				// Add the rest
				Add(lst, repl, ofs, i);

				replaces = lst.ToArray();
			} // ctor

			private static void Add(List<object> lst, string repl, int offset, int current)
			{
				var length = current - offset;
				if (length == 0)
					return;

				lst.Add(repl.Substring(offset, length));
			} // proc Add

			protected override string MatchEvaluatorImpl(Match m)
			{
				var result = new string[replaces.Length];

				for (var i = 0; i < result.Length; i++)
				{
					if (replaces[i] is string s)
						result[i] = s;
					else if (replaces[i] is int idx)
					{
						if (idx == 0)
							result[i] = m.Value;
						else if (idx <= m.Groups.Count)
							result[i] = m.Groups[idx].Value;
						else
							result[i] = String.Empty;
					}
					else
						result[i] = String.Empty;
				}

				return String.Concat(result);
			} // func MatchEvaluator
		} // class GSubLuaTableMatchEvaluator

		#endregion

		#endregion

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-string.gsub </summary>
		/// <param name="s"></param>
		/// <param name="pattern"></param>
		/// <param name="repl"></param>
		/// <param name="n"></param>
		/// <returns></returns>
		public static LuaResult gsub(this string s, string pattern, object repl, int? n = null)
		{
			if (translateRegEx)
				return LuaPatternReplace.Replace(s, pattern, repl, n);

			var regex = new Regex(pattern);

			if (n <= 0)
				n = Int32.MaxValue;

			GSubMatchEvaluator matchEvaluator;
			if (repl is LuaTable table)
				matchEvaluator = new GSubLuaTableMatchEvaluator(table);
			else if (repl is Delegate || repl is ILuaMethod)
				matchEvaluator = new GSubFunctionMatchEvaluator(repl);
			else
				matchEvaluator = new GSubStringMatchEvaluator((string)Lua.RtConvertValue(repl, typeof(string)));

			var r = regex.Replace(s, matchEvaluator.MatchEvaluator, n ?? Int32.MaxValue);

			return new LuaResult(r, matchEvaluator.MatchCount);
		} // func gsub

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-string.len </summary>
		/// <param name="s"></param>
		/// <returns></returns>
		public static int len(this string s)
			=> s == null ? 0 : LuaString.Length(s);

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-string.lower </summary>
		/// <param name="s"></param>
		/// <returns></returns>
		public static string lower(this string s)
			=> ChangeAsciiCase(s, upper: false);

		private static string ChangeAsciiCase(string s, bool upper)
		{
			if (String.IsNullOrEmpty(s))
				return s;

			// UTF-8 continuation and lead bytes are outside both letter ranges.
			var bytes = LuaString.Bytes(s).ToArray();
			var first = upper ? 'a' : 'A';
			for (var i = 0; i < bytes.Length; i++)
				if ((uint)(bytes[i] - first) < 26)
					bytes[i] ^= 0x20;
			return LuaString.Decode(bytes);
		}

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-string.match </summary>
		/// <param name="s"></param>
		/// <param name="pattern"></param>
		/// <param name="init"></param>
		/// <returns></returns>
		public static LuaResult match(this string s, string pattern, int init = 1)
		{
			if (s == null || pattern == null)
				return LuaResult.Empty;

			if (translateRegEx)
				return Search(s, pattern, init, find: false);

			var start = SearchStart(s.Length, init);

			if (s.Length == 0 || pattern.Length == 0)
				return LuaResult.Empty;
			return MatchResult(new Regex(pattern).Match(s, start));
		} // func match

		private static LuaResult MatchResult(Match m)
		{
			if (!m.Success)
				return LuaResult.Empty;
			if (m.Groups.Count == 1)
				return new LuaResult(m.Value);

			var result = new object[m.Groups.Count - 1];
			for (var i = 1; i < m.Groups.Count; i++)
				result[i - 1] = m.Groups[i].Value;
			return result;
		}

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-string.rep </summary>
		/// <param name="s"></param>
		/// <param name="n"></param>
		/// <param name="sep"></param>
		/// <returns></returns>
		public static string rep(this string s, int n, string sep = "")
		{
			if (n <= 0)
				return String.Empty;
			return LuaString.Canonicalize(String.Join(sep, Enumerable.Repeat(s, n)));
		} // func rep

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-string.reverse </summary>
		/// <param name="s"></param>
		/// <returns></returns>
		public static string reverse(this string s)
		{
			if (String.IsNullOrEmpty(s))
				return s;

			var bytes = LuaString.Bytes(s).ToArray();
			Array.Reverse(bytes);
			return LuaString.Decode(bytes);
		} // func reverse

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-string.sub </summary>
		/// <param name="s"></param>
		/// <param name="i"></param>
		/// <param name="j"></param>
		/// <returns></returns>
		public static string sub(this string s, int i, int j = -1)
		{
			if (String.IsNullOrEmpty(s) || j == 0)
				return String.Empty;

			return LuaString.Decode(ByteRange(s, i, j));
		} // func sub

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-string.upper </summary>
		/// <param name="s"></param>
		/// <returns></returns>
		public static string upper(this string s)
			=> ChangeAsciiCase(s, upper: true);

		/// <summary>Pack values according to a Lua binary format.</summary>
		public static string pack(this string format, [LuaArgumentList] params object[] args)
			=> LuaPack.Pack(format, args);

		/// <summary>Get the size in bytes of a fixed Lua binary format.</summary>
		public static int packsize(this string format)
			=> LuaPack.PackSize(format);

		/// <summary>Unpack data and return the fields followed by the next one-based position.</summary>
		public static LuaResult unpack(this string format, [LuaArgumentList] params object[] args)
			=> LuaPack.Unpack(format, args);

		/// <summary>Set this member to <c>false</c> to use native (.net) regex syntax.</summary>
		public static bool __TranslateRegEx { get { return translateRegEx; } set { translateRegEx = value; } }
	} // class LuaLibraryString

	#endregion

	#region -- Mathematical Functions -------------------------------------------------

	/// <summary>Reimplements methods of the math package.</summary>
	public static class LuaLibraryMath
	{
		private static bool IsInteger(object x)
			=> x is LuaInteger or int or long or byte or sbyte or short or ushort or uint or ulong and <= long.MaxValue;

		private static object IntegerOrFloat(double x)
			=> LuaEmit.IsExactInteger(x) ? Lua.BoxInteger((long)x) : x;

		// LuaType exposes the public, typed math functions to CLR callers. For
		// these functions Lua needs the unconverted values, even through aliases.
		internal static class LuaFunctions
		{
			private static LuaRuntimeException ArgumentError(string name, int index, string reason)
				=> new LuaRuntimeException($"bad argument #{index} to 'math.{name}' ({reason})", 1, true);

			private static double Number(object x, string name, int index = 1)
			{
				var value = x is string text ? Lua.RtParseLuaNumber(text, true) : x;
				if (value != null && (LuaEmit.IsLuaNumber(value.GetType()) || value is decimal))
					return Convert.ToDouble(value);
				throw ArgumentError(name, index, $"number expected, got {LuaGlobal.LuaTypeTest(x)}");
			}

			public static object abs(object x)
			{
				if (!IsInteger(x))
					return Math.Abs(Number(x, nameof(abs)));
				var n = Convert.ToInt64(x);
				return Lua.BoxInteger(n < 0 ? unchecked(-n) : n);
			}

			public static object floor(object x)
				=> IsInteger(x) ? x : IntegerOrFloat(Math.Floor(Number(x, nameof(floor))));

			public static object ceil(object x)
				=> IsInteger(x) ? x : IntegerOrFloat(Math.Ceiling(Number(x, nameof(ceil))));

			public static object fmod(object x, object y)
			{
				if (!IsInteger(x) || !IsInteger(y))
					return Number(x, nameof(fmod)) % Number(y, nameof(fmod), 2);

				var divisor = Convert.ToInt64(y);
				if (divisor == 0)
					throw ArgumentError(nameof(fmod), 2, "zero");
				// The CLR throws on long.MinValue % -1.
				return Lua.BoxInteger(divisor == -1 ? 0 : Convert.ToInt64(x) % divisor);
			}

			public static LuaResult modf(object x)
				=> IsInteger(x) ? new LuaResult(x, 0.0) : LuaLibraryMath.modf(Number(x, nameof(modf)));

			public static object tointeger([LuaArgumentList] params object[] args)
			{
				if (args.Length == 0)
					throw ArgumentError(nameof(tointeger), 1, "value expected");
				return ToLuaInteger(args[0]) ?? new LuaResult((object)null);
			}

			public static object random(object m = null, object n = null)
			{
				var value = LuaLibraryMath.random(m, n);
				return value is int integer ? new LuaInteger(integer) : value;
			}

			public static LuaResult frexp(double x)
				=> LuaLibraryMath.frexp(x).WithLuaIntegers();

			public static object max([LuaArgumentList] params object[] args)
				=> Extremum(args, true);

			public static object min([LuaArgumentList] params object[] args)
				=> Extremum(args, false);

			private static object Extremum(object[] args, bool maximum)
			{
				if (args.Length == 0)
					throw ArgumentError(maximum ? nameof(max) : nameof(min), 1, "value expected");

				// Comparing strictly from the first value preserves ties and NaNs.
				var best = args[0];
				for (var i = 1; i < args.Length; i++)
				{
					if (maximum ? LessThan(best, args[i]) : LessThan(args[i], best))
						best = args[i];
				}
				return best ?? new LuaResult((object)null);
			}

			private static bool LessThan(object a, object b)
			{
				if (a is string left && b is string right)
					return LuaString.Compare(left, right) < 0;
				if (type(a) != null && type(b) != null)
				{
					if (IsInteger(a))
					{
						var i = Convert.ToInt64(a);
						return IsInteger(b) ? i < Convert.ToInt64(b)
							: LuaEmit.Ordered(i, Convert.ToDouble(b), System.Linq.Expressions.ExpressionType.LessThan);
					}
					var f = Convert.ToDouble(a);
					return IsInteger(b) ? LuaEmit.Ordered(Convert.ToInt64(b), f, System.Linq.Expressions.ExpressionType.GreaterThan)
						: f < Convert.ToDouble(b);
				}

				var handler = (a as LuaTable)?.MetaTable?.GetMemberValue("__lt", rawGet: true)
					?? (b as LuaTable)?.MetaTable?.GetMemberValue("__lt", rawGet: true);
				if (handler != null)
				{
					var result = Lua.RtInvokeRaw(handler, a, b);
					var first = result is ILuaValues values ? values.Value : result;
					return first is not null and not false;
				}
				throw new LuaRuntimeException($"attempt to compare {LuaGlobal.LuaTypeTest(a)} with {LuaGlobal.LuaTypeTest(b)}", 1, true);
			}
		}

		private static Random rand = null;

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-math.abs </summary>
		/// <param name="x"></param>
		/// <returns></returns>
		public static double abs(double x)
			=> Math.Abs(x);

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-math.acos </summary>
		/// <param name="x"></param>
		/// <returns></returns>
		public static double acos(double x)
			=> Math.Acos(x);

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-math.asin </summary>
		/// <param name="x"></param>
		/// <returns></returns>
		public static double asin(double x)
			=> Math.Asin(x);

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-math.atan </summary>
		/// <param name="x"></param>
		/// <returns></returns>
		public static double atan(double x)
			=> Math.Atan(x);

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-math.atan </summary>
		/// <param name="y"></param>
		/// <param name="x"></param>
		/// <returns></returns>
		public static double atan(double y, double x)
			=> Math.Atan2(y, x);

		/// <summary>Implementation of http://www.lua.org/manual/5.2/manual.html#pdf-math.atan2 </summary>
		/// <param name="y"></param>
		/// <param name="x"></param>
		/// <returns></returns>
		public static double atan2(double y, double x)
			=> Math.Atan2(y, x);

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-math.ceil </summary>
		/// <param name="x"></param>
		/// <returns></returns>
		public static double ceil(double x)
			=> Math.Ceiling(x);

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-math.cos </summary>
		/// <param name="x"></param>
		/// <returns></returns>
		public static double cos(double x)
			=> Math.Cos(x);

		/// <summary>Implementation of http://www.lua.org/manual/5.2/manual.html#pdf-math.cosh </summary>
		/// <param name="x"></param>
		/// <returns></returns>
		public static double cosh(double x)
			=> Math.Cosh(x);

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-math.deg </summary>
		/// <param name="x"></param>
		/// <returns></returns>
		public static double deg(double x)
			=> x * 180.0 / Math.PI;

		/// <summary>Implementation of  </summary>
		/// <param name="x"></param>
		/// <returns></returns>
		public static double exp(double x)
			=> Math.Exp(x);

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-math.floor </summary>
		/// <param name="x"></param>
		/// <returns></returns>
		public static double floor(double x)
			=> Math.Floor(x);

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-math.fmod </summary>
		/// <param name="x"></param>
		/// <param name="y"></param>
		/// <returns></returns>
		public static double fmod(double x, double y)
			=> x % y;

		/// <summary>Returns m and e such that x = m2e, e is an integer and the absolute value of m is in the range [0.5, 1) (or zero when x is zero, http://www.lua.org/manual/5.2/manual.html#pdf-math.frexp).</summary>
		/// <param name="x"></param>
		/// <returns></returns>
		public static LuaResult frexp(double x)
		{
			var exponent = (x == 0.0) ? 0 : (int)(1 + Math.Log(Math.Abs(x), 2));
			var mantissa = x * (Math.Pow(2, -exponent));
			return new LuaResult(mantissa, exponent);
		} // func frexp

		/// <summary>The value HUGE_VAL, a value larger than or equal to any other numerical value (http://www.lua.org/manual/5.3/manual.html#pdf-math.huge).</summary>
		public static double huge => Double.PositiveInfinity;

		/// <summary>Implementation of http://www.lua.org/manual/5.2/manual.html#pdf-math.ldexp </summary>
		/// <param name="m"></param>
		/// <param name="e"></param>
		/// <returns></returns>
		public static double ldexp(double m, int e)
			=> m * Math.Pow(2, e); // Returns m2e (e should be an integer).

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-math.log </summary>
		/// <param name="x"></param>
		/// <param name="b"></param>
		/// <returns></returns>
		public static double log(double x, double b = Math.E)
			=> Math.Log(x, b);

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-math.max </summary>
		/// <param name="x"></param>
		/// <returns></returns>
		public static double max(double[] x)
		{
			if (x == null || x.Length == 0)
				throw new LuaRuntimeException(Properties.Resources.rsNumberExpected, 1, true);

			var r = Double.MinValue;
			for (var i = 0; i < x.Length; i++)
			{
				if (r < x[i])
					r = x[i];
			}

			return r;
		} // func max

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-math.min </summary>
		/// <param name="x"></param>
		/// <returns></returns>
		public static double min(double[] x)
		{
			if (x == null || x.Length == 0)
				throw new LuaRuntimeException(Properties.Resources.rsNumberExpected, 1, true);

			var r = Double.MaxValue;
			for (var i = 0; i < x.Length; i++)
			{
				if (r > x[i])
					r = x[i];
			}

			return r;
		} // func min

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-math.modf </summary>
		/// <param name="x"></param>
		/// <returns></returns>
		public static LuaResult modf(double x)
		{
			var integral = Math.Truncate(x);
			return new LuaResult(IntegerOrFloat(integral), x == integral ? 0.0 : x - integral);
		} // func modf

		/// <summary>Implementation of http://www.lua.org/manual/5.2/manual.html#pdf-math.pow </summary>
		/// <param name="x"></param>
		/// <param name="y"></param>
		/// <returns></returns>
		public static double pow(double x, double y)
			=> Math.Pow(x, y);

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-math.rad </summary>
		/// <param name="x"></param>
		/// <returns></returns>
		public static double rad(double x)
			=> x * Math.PI / 180.0;

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-math.random </summary>
		/// <param name="m"></param>
		/// <param name="n"></param>
		/// <returns></returns>
		public static object random(object m = null, object n = null)
		{
			if (rand == null)
				rand = new Random();

			if (m == null && n == null)
				return rand.NextDouble();
			else if (m != null && n == null)
				return rand.Next(1, Convert.ToInt32(m));
			else
				return rand.Next(Convert.ToInt32(m), Convert.ToInt32(n));
		} // func random

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-math.randomseed </summary>
		/// <param name="x"></param>
		public static void randomseed(object x)
		{
			int seed;
			if (x == null)
				seed = Environment.TickCount;
			else
			{
				var tc = LuaEmit.GetTypeCode(x.GetType());
				if (tc >= LuaEmitTypeCode.Byte && tc <= LuaEmitTypeCode.Decimal)
					seed = Convert.ToInt32(x);
				else if (tc == LuaEmitTypeCode.DateTime)
					seed = unchecked((int)((DateTime)x).ToFileTime());
				else
					seed = x.GetHashCode();
			}
			rand = new Random(seed);
		} // proc randomseed

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-math.sin </summary>
		/// <param name="x"></param>
		/// <returns></returns>
		public static double sin(double x)
			=> Math.Sin(x);

		/// <summary>Implementation of http://www.lua.org/manual/5.2/manual.html#pdf-math.sinh </summary>
		/// <param name="x"></param>
		/// <returns></returns>
		public static double sinh(double x)
			=> Math.Sinh(x);

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-math.sqrt </summary>
		/// <param name="x"></param>
		/// <returns></returns>
		public static double sqrt(double x)
			=> Math.Sqrt(x);

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-math.tan </summary>
		/// <param name="x"></param>
		/// <returns></returns>
		public static double tan(double x)
			=> Math.Tan(x);

		/// <summary>Implementation of http://www.lua.org/manual/5.2/manual.html#pdf-math.tanh </summary>
		/// <param name="x"></param>
		/// <returns></returns>
		public static double tanh(double x)
			=> Math.Tanh(x);

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-math.type </summary>
		/// <param name="x"></param>
		/// <returns></returns>
		public static string type(object x)
		{
			if (x == null)
				return null;
			else
			{
				switch (LuaEmit.GetTypeCode(x.GetType()))
				{
					case LuaEmitTypeCode.Byte:
					case LuaEmitTypeCode.SByte:
					case LuaEmitTypeCode.Int16:
					case LuaEmitTypeCode.UInt16:
					case LuaEmitTypeCode.Int32:
					case LuaEmitTypeCode.UInt32:
					case LuaEmitTypeCode.Int64:
					case LuaEmitTypeCode.UInt64:
						return "integer";
					case LuaEmitTypeCode.Double:
					case LuaEmitTypeCode.Single:
					case LuaEmitTypeCode.Decimal:
						return "float";
					default:
						return null;
				}
			}
		} // func type

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-math.tointeger </summary>
		/// <param name="x"></param>
		/// <returns></returns>
		public static object tointeger(object x)
			=> LuaInteger.ToClr(ToLuaInteger(x));

		internal static object ToLuaInteger(object x)
		{
			if (x is string text)
				x = Lua.RtParseLuaNumber(text, true);
			if (IsInteger(x))
				return Lua.BoxInteger(Convert.ToInt64(x));
			if (x is float or double)
			{
				var f = Convert.ToDouble(x);
				if (LuaEmit.IsExactInteger(f))
					return Lua.BoxInteger((long)f);
			}
			if (x is decimal d && d >= long.MinValue && d <= long.MaxValue && decimal.IsInteger(d))
				return Lua.BoxInteger((long)d);
			return null;
		} // func tointeger

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-math.ult </summary>
		/// <param name="m"></param>
		/// <param name="n"></param>
		/// <returns></returns>
		public static bool ult(long m, long n)
			=> unchecked((ulong)m < (ulong)n);

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-math.pi </summary>
		public static double pi => Math.PI;
		/// <summary>Maps Math.E</summary>
		public static double e => Math.E;

		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-math.mininteger </summary>
		public static long mininteger => Int64.MinValue;
		/// <summary>Implementation of http://www.lua.org/manual/5.3/manual.html#pdf-math.maxinteger </summary>
		public static long maxinteger => Int64.MaxValue;
	} // clas LuaLibraryMath

	#endregion

	#region -- Bitwise Operations -----------------------------------------------------

	/// <summary>Reimplements methods of the bit32 package.</summary>
	public static class LuaLibraryBit32
	{
		/// <summary>Implementation of http://www.lua.org/manual/5.2/manual.html#pdf-bit32.arshift </summary>
		/// <param name="x"></param>
		/// <param name="disp"></param>
		/// <returns></returns>
		public static uint arshift(int x, Nullable<int> disp = null)
			=> Shift(unchecked((uint)x), Displacement(disp), right: true, arithmetic: true);

		private static int Displacement(int? disp)
			=> disp ?? throw new LuaRuntimeException("Number for arg #2 (disp) expected.", null);

		internal static uint Shift(uint value, long count, bool right, bool arithmetic = false)
		{
			// A signed shift by 31 already fills every bit with the sign bit.
			if (arithmetic && count >= 0)
				return unchecked((uint)((int)value >> (int)Math.Min(count, 31)));

			// Guard before both negation and narrowing, including the minimum integer.
			if (count <= -32 || count >= 32)
				return 0;
			var distance = right ? -(int)count : (int)count;
			return distance < 0 ? value >> -distance : value << distance;
		}

		/// <summary>Implementation of http://www.lua.org/manual/5.2/manual.html#pdf-bit32.band </summary>
		/// <param name="ands"></param>
		/// <returns></returns>
		public static uint band(params uint[] ands)
		{
			uint r = 0xFFFFFFFF;
			for (var i = 0; i < ands.Length; i++)
				r &= ands[i];
			return r;
		} // func band

		/// <summary>Implementation of http://www.lua.org/manual/5.2/manual.html#pdf-bit32.bnot </summary>
		/// <param name="x"></param>
		/// <returns></returns>
		public static uint bnot(uint x)
			=> ~x;

		/// <summary>Implementation of http://www.lua.org/manual/5.2/manual.html#pdf-bit32.bor </summary>
		/// <param name="ors"></param>
		/// <returns></returns>
		public static uint bor(params uint[] ors)
		{
			uint r = 0;
			if (ors != null)
			{
				for (var i = 0; i < ors.Length; i++)
					r |= ors[i];
			}
			return r;
		} // func bor

		/// <summary>Implementation of http://www.lua.org/manual/5.2/manual.html#pdf-bit32.btest </summary>
		/// <param name="tests"></param>
		/// <returns></returns>
		public static bool btest(params uint[] tests)
			=> band(tests) != 0;

		/// <summary>Implementation of http://www.lua.org/manual/5.2/manual.html#pdf-bit32.bxor </summary>
		/// <param name="xors"></param>
		/// <returns></returns>
		public static uint bxor(params uint[] xors)
		{
			uint r = 0;
			if (xors != null)
			{
				for (var i = 0; i < xors.Length; i++)
					r ^= xors[i];
			}
			return r;
		} // func bxor

		private static uint CreateBitMask(int field, int width)
		{
			if (field < 0 || width <= 0 || field > 32 - width)
				throw new ArgumentException();

			return width == 32 ? (uint)0xFFFFFFFF : unchecked(((uint)1 << width) - 1);
		} // func CreateBitMask

		/// <summary>Implementation of http://www.lua.org/manual/5.2/manual.html#pdf-bit32.extract </summary>
		/// <param name="n"></param>
		/// <param name="field"></param>
		/// <param name="width"></param>
		/// <returns></returns>
		public static uint extract(uint n, int field, int width = 1)
			=> (n >> field) & CreateBitMask(field, width);

		/// <summary>Implementation of http://www.lua.org/manual/5.2/manual.html#pdf-bit32.replace </summary>
		/// <param name="n"></param>
		/// <param name="v"></param>
		/// <param name="field"></param>
		/// <param name="width"></param>
		/// <returns></returns>
		public static uint replace(uint n, uint v, int field, int width = 1)
		{
			var m = CreateBitMask(field, width) << field;
			return (n & ~m) | ((v << field) & m);
		} // func replace

		/// <summary>Implementation of http://www.lua.org/manual/5.2/manual.html#pdf-bit32.lrotate </summary>
		/// <param name="x"></param>
		/// <param name="disp"></param>
		/// <returns></returns>
		public static uint lrotate(uint x, Nullable<int> disp = null)
			=> System.Numerics.BitOperations.RotateLeft(x, Displacement(disp));

		/// <summary>Implementation of http://www.lua.org/manual/5.2/manual.html#pdf-bit32.lshift </summary>
		/// <param name="x"></param>
		/// <param name="disp"></param>
		/// <returns></returns>
		public static uint lshift(uint x, Nullable<int> disp = null)
			=> Shift(x, Displacement(disp), right: false);

		/// <summary>Implementation of http://www.lua.org/manual/5.2/manual.html#pdf-bit32.rrotate </summary>
		/// <param name="x"></param>
		/// <param name="disp"></param>
		/// <returns></returns>
		public static uint rrotate(uint x, Nullable<int> disp = null)
			=> System.Numerics.BitOperations.RotateRight(x, Displacement(disp));

		/// <summary>Implementation of http://www.lua.org/manual/5.2/manual.html#pdf-bit32.rshift </summary>
		/// <param name="x"></param>
		/// <param name="disp"></param>
		/// <returns></returns>
		public static uint rshift(uint x, Nullable<int> disp = null)
			=> Shift(x, Displacement(disp), right: true);
	} // class LuaLibraryBit32

	#endregion

	#region -- Debug functions --------------------------------------------------------

	internal static class LuaLibraryDebug
	{
		internal static LuaTable CreateLibrary(Func<object[], LuaResult> getmetatable)
			=> new LuaTable
			{
				[nameof(getmetatable)] = getmetatable,
				[nameof(getinfo)] = (Func<object, object, LuaTable>)getinfo,
				[nameof(traceback)] = (Func<object, object, object>)traceback,
				[nameof(getupvalue)] = (Func<object, int, LuaResult>)getupvalue,
				[nameof(upvalueid)] = (Func<object, int, LuaResult>)upvalueid,
				[nameof(setupvalue)] = (Func<object, int, object, LuaResult>)setupvalue,
				[nameof(upvaluejoin)] = (Action<object, int, object, int>)upvaluejoin
			};

		public static LuaTable getinfo(object target, object options = null)
			=> LuaCallFrame.GetInfo(target, options);

		public static object traceback(object message = null, object level = null)
			=> LuaTraceback.Debug(message, level);

		public static LuaResult getupvalue(object f, int index)
			=> Lua.RtGetUpValue(f as Delegate, index);

		public static LuaResult upvalueid(object f, int index)
			=> new LuaResult(Lua.RtUpValueId(f as Delegate, index));

		public static LuaResult setupvalue(object f, int index, object v)
			=> new LuaResult(Lua.RtSetUpValue(f as Delegate, index, v));

		public static void upvaluejoin(object f1, int n1, object f2, int n2)
			=> Lua.RtUpValueJoin(f1 as Delegate, n1, f2 as Delegate, n2);
	} // class LuaLibraryDebug

	#endregion

	#region -- class LuaFilePackage ---------------------------------------------------

	/// <summary>default files are not supported.</summary>
	public sealed class LuaFilePackage
	{
		private Encoding defaultEncoding = Encoding.ASCII;

		private LuaFile defaultOutput = null;
		private LuaFile defaultInput = null;

		/// <summary></summary>
		/// <param name="filename"></param>
		/// <param name="mode"></param>
		/// <returns></returns>
		public LuaResult open(string filename, string mode = "r")
		{
			try
			{
				return new LuaResult(LuaFileStream.OpenFile(filename, mode, defaultEncoding));
			}
			catch (Exception e)
			{
				return new LuaResult(null, e.Message);
			}
		} // func open

		/// <summary>Returns an iterator over a named file or the current default input.</summary>
		public LuaResult lines(params object[] args)
		{
			if (args == null || args.Length == 0)
				return DefaultInput.lines();

			var formats = args[1..];
			if (args[0] == null)
				return DefaultInput.lines(formats);

			var file = LuaFileStream.OpenFile((string)args[0], "r", defaultEncoding);
			return file.CreateLinesIterator(formats, true);
		}

		/// <summary></summary>
		/// <param name="file"></param>
		/// <returns></returns>
		public LuaResult close(LuaFile file = null)
		{
			if (file != null)
				return file.close();
			else if (defaultOutput != null)
			{
				LuaResult r = defaultOutput.close();
				defaultOutput = null;
				return r;
			}
			else
				return null;
		} // proc close

		/// <summary></summary>
		/// <param name="file"></param>
		/// <returns></returns>
		public LuaFile input(object file = null)
		{
			// Existing iterators can still reference the previous default input.
			if (file is string fileName)
				defaultInput = LuaFileStream.OpenFile(fileName, "r", defaultEncoding);
			else if (file is LuaFile handle)
				defaultInput = handle;
			return DefaultInput;
		}

		/// <summary></summary>
		/// <param name="file"></param>
		/// <returns></returns>
		public LuaFile output(object file = null)
			=> InOutOpen(file, defaultEncoding, ref defaultOutput);

		private static LuaFile InOutOpen(object file, Encoding defaultEncoding, ref LuaFile fileVar)
		{
			switch (file)
			{
				case string fileName:
					fileVar?.close();
					fileVar = LuaFileStream.OpenFile(fileName, "w", defaultEncoding);
					break;
				case LuaFile handle:
					if (handle == defaultInOut.Value)
						fileVar = null;
					else
					{
						fileVar?.close();
						fileVar = handle;
					}
					break;
			}
			return fileVar ?? defaultInOut.Value;
		} // func InOutOpen

		/// <summary></summary>
		public void flush()
			=> DefaultOutput.flush();

		/// <summary></summary>
		/// <param name="args"></param>
		/// <returns></returns>
		public LuaResult read(object[] args)
			=> DefaultInput.read(args) ?? LuaResult.Empty;

		/// <summary></summary>
		/// <param name="args"></param>
		/// <returns></returns>
		public LuaResult write(object[] args)
		 => DefaultOutput.write(args) ?? LuaResult.Empty;

		/// <summary></summary>
		/// <returns></returns>
		public LuaFile tmpfile()
			=> tmpfilenew();

		/// <summary></summary>
		/// <returns></returns>
		public LuaFile tmpfilenew()
			=> LuaTempFile.Create(Path.GetTempFileName(), defaultEncoding);

		/// <summary></summary>
		/// <param name="obj"></param>
		/// <returns></returns>
		public string type(object obj)
			=> obj is LuaFile ? LuaGlobal.LuaTypeTest(obj) : null;

		/// <summary></summary>
		/// <param name="program"></param>
		/// <param name="mode"></param>
		/// <returns></returns>
		public LuaFile popen(string program, string mode = "r")
		{
			var psi = LuaLibraryOS.CreateProcessStartInfo(program);
			psi.RedirectStandardOutput = mode.IndexOf('r') >= 0;
			psi.RedirectStandardInput = mode.IndexOf('w') >= 0;
			psi.UseShellExecute = false;
			psi.CreateNoWindow = true;

			if (psi.RedirectStandardOutput)
				psi.StandardOutputEncoding = defaultEncoding;

			return new LuaFileProcess(Process.Start(psi), psi.RedirectStandardOutput, psi.RedirectStandardInput);
		} // func popen

		/// <summary>Defines the encoding for stdout</summary>
		public Encoding DefaultEncoding
		{
			get => defaultEncoding;
			set
			{
				if (value == null)
					defaultEncoding = Encoding.ASCII;
				else defaultEncoding = value;
			}
		} // prop DefaultEncoding

		private LuaFile DefaultInput => defaultInput ?? defaultInOut.Value;
		private LuaFile DefaultOutput => defaultOutput ?? defaultInOut.Value;

		#region -- class LuaProcessPipe -----------------------------------------------

		private sealed class LuaProcessPipe : LuaFile
		{
			public LuaProcessPipe()
				: base(Console.In, Console.Out)
			{
			}

			protected override void Dispose(bool disposing)
				=> flush();

			public override LuaResult close() => LuaResult.Empty;
		} // class LuaProcessPipe

		#endregion

		private static readonly Lazy<LuaFile> defaultInOut;

		static LuaFilePackage()
		{
			defaultInOut = new Lazy<LuaFile>(
				() => new LuaProcessPipe(),
				true
			);
		} // sctor
	} // class LuaFilePackage

	#endregion

	#region -- class LuaLibraryPackage ------------------------------------------------

	/// <summary></summary>
	public sealed class LuaLibraryPackage
	{
		/// <summary></summary>
		public const string CurrentDirectoryPathVariable = "%currentdirectory%";
		/// <summary></summary>
		public const string ExecutingDirectoryPathVariable = "%executingdirectory%";

		private readonly object packageLock = new object();
		private Dictionary<string, WeakReference<LuaChunk>> compiledModules;

		private string[] paths;
		private LuaCompileOptions compileOptions = null;

		/// <summary></summary>
		/// <param name="global"></param>
		public LuaLibraryPackage(LuaGlobal global)
		{
			this.loaded = global.LoadedModules;
			this.path = Environment.GetEnvironmentVariable("LUA_PATH") is { } luaPath
				? $"{CurrentDirectoryPathVariable};{luaPath}"
				: CurrentDirectoryPathVariable;
		} // ctor

		internal LuaChunk FindModuleChunk(LuaGlobal global, string moduleName, out string fileName, out string missingFiles)
		{
			fileName = FindFile(Candidates(paths, ModulePath(moduleName, ".", DirectorySeparator)), out var misses);
			missingFiles = misses == null ? null : "\n\t" + misses;
			if (fileName == null)
				return null;

			var stamp = File.GetLastWriteTime(fileName);

			lock (packageLock)
			{
				// Only inherit the tracking preference. Package-specific binder and
				// debugger options retain their existing defaults.
				var track = compileOptions?.TrackSourceLocations ?? global.DefaultCompileOptions?.TrackSourceLocations ?? true;
				var cacheId = fileName + ";" + stamp.ToString("o") + (track ? ";tracked" : ";plain");
				compiledModules ??= new();
				if (compiledModules.TryGetValue(cacheId, out var reference) && reference.TryGetTarget(out var cached))
					return cached;

				var options = compileOptions;
				if (options == null && !track)
					options = new LuaCompileOptions { TrackSourceLocations = false };
				var chunk = global.Lua.CompileChunk(fileName, options, new KeyValuePair<string, Type>("...", typeof(object[])));
				compiledModules[cacheId] = new WeakReference<LuaChunk>(chunk);
				return chunk;
			}
		} // func FindModuleChunk

		private static readonly string DirectorySeparator = System.IO.Path.DirectorySeparatorChar.ToString();

		private static string ModulePath(string name, string separator, string replacement)
			=> separator.Length == 0 ? name : name.Replace(separator, replacement);

		/// <summary>Find the first readable file without loading the module.</summary>
		public LuaResult searchpath([LuaArgumentList] params object[] args)
		{
			string Argument(int index, string fallback = null)
			{
				if (index > args.Length)
					return fallback ?? throw LuaLibraryArguments.Error("package", nameof(searchpath), index, "string expected, got no value");
				var value = args[index - 1];
				if (value == null && fallback != null)
					return fallback;
				return LuaTable.ConcatString(value)
					?? throw LuaLibraryArguments.Error("package", nameof(searchpath), index, $"string expected, got {LuaLibraryArguments.ArgumentType(value)}");
			}

			var name = Argument(1);
			var templates = Argument(2);
			var modulePath = ModulePath(name, Argument(3, "."), Argument(4, DirectorySeparator));
			var file = FindFile(Candidates(templates.Split(';'), modulePath), out var missingFiles);
			return file == null ? new LuaResult(null, missingFiles) : new LuaResult(file);
		}

		private static IEnumerable<string> Candidates(string[] templates, string modulePath)
		{
			foreach (var entry in templates)
			{
				if (String.IsNullOrEmpty(entry))
					continue;

				// NeoLua also accepts bare directories and host variables in package.path.
				var template = entry;
				if (template.Contains(CurrentDirectoryPathVariable))
					template = template.Replace(CurrentDirectoryPathVariable, Environment.CurrentDirectory);
				if (template.Contains(ExecutingDirectoryPathVariable))
					template = template.Replace(ExecutingDirectoryPathVariable, System.IO.Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location));
				if (!template.Contains('?') && Directory.Exists(template))
					template = System.IO.Path.Combine(template, "?.lua");

				yield return template.Replace("?", modulePath);
			}
		}

		private static string FindFile(IEnumerable<string> candidates, out string missingFiles)
		{
			StringBuilder misses = null;
			foreach (var file in candidates)
			{
				if (File.Exists(file))
				{
					try
					{
						using var stream = File.OpenRead(file);
						missingFiles = null;
						return file;
					}
					catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
					{
						// Lua skips unreadable files and continues to the next template.
					}
				}

				if (misses != null)
					misses.Append("\n\t");
				(misses ??= new StringBuilder()).Append("no file '").Append(file).Append("'");
			}
			missingFiles = misses?.ToString();
			return null;
		}

		/// <summary></summary>
		public LuaTable loaded { get; private set; }
		/// <summary>Module loaders searched before Lua files.</summary>
		public LuaTable preload { get; } = new LuaTable();
		/// <summary></summary>
		public string path
		{
			get => String.Join(";", paths);
			set
			{
				paths = String.IsNullOrEmpty(value)
					? Array.Empty<string>()
					: value.Split(';');
			}
		} // prop Path

		/// <summary></summary>
		public string[] Path => paths;
		/// <summary></summary>
		public LuaCompileOptions CompileOptions { get => compileOptions; set => compileOptions = value; }
	} // class LuaLibraryPackage

	#endregion

	#region -- Operating System Facilities --------------------------------------------

	internal static class LuaLibraryOS
	{
		private static readonly DateTime unixStartTime = new DateTime(1970, 1, 1, 0, 0, 0, 0, DateTimeKind.Local);

		public static LuaResult clock()
			=> new LuaResult(Process.GetCurrentProcess().TotalProcessorTime.TotalSeconds);

		/// <summary>Converts a number representing the date and time back to some higher-level representation.</summary>
		/// <param name="format">Format string. Same format as the C <see href="http://www.cplusplus.com/reference/ctime/strftime/">strftime()</see> function.</param>
		/// <param name="time">Numeric date-time. It defaults to the current date and time.</param>
		/// <returns>Formatted date string, or table of time information.</returns>
		/// <remarks>by PapyRef</remarks>
		public static object date(string format, object time)
		{
			// Unix timestamp is seconds past epoch. Epoch date for time_t is 00:00:00 UTC, January 1, 1970.
			DateTime dt;

			var toUtc = format != null && format.Length > 0 && format[0] == '!';

			if (time == null)
				dt = toUtc ? DateTime.UtcNow : DateTime.Now;
			else if (time is DateTime dt2)
			{
				dt = dt2;
				switch (dt.Kind)
				{
					case DateTimeKind.Utc:
						if (!toUtc)
							dt = dt.ToLocalTime();
						break;
					default:
						if (toUtc)
							dt = dt.ToUniversalTime();
						break;
				}
			}
			else
			{
				dt = unixStartTime.AddSeconds((long)Lua.RtConvertValue(time, typeof(long)));
				if (toUtc)
					dt = dt.ToUniversalTime();
			}

			// Date and time expressed as coordinated universal time (UTC).
			if (toUtc)
				format = format.Substring(1);

			if (String.Compare(format, "*t", false) == 0)
			{
				var lt = new LuaTable
				{
					["year"] = dt.Year,
					["month"] = dt.Month,
					["day"] = dt.Day,
					["hour"] = dt.Hour,
					["min"] = dt.Minute,
					["sec"] = dt.Second,
					["wday"] = (int)dt.DayOfWeek,
					["yday"] = dt.DayOfYear,
					["isdst"] = (dt.Kind == DateTimeKind.Local ? true : false)
				};
				return lt;
			}
			else
				return AT.MIN.Tools.ToStrFTime(dt, format);
		} // func date

		/// <summary>Calculate the current date and time, coded as a number. That number is the number of seconds since 
		/// Epoch date, that is 00:00:00 UTC, January 1, 1970. When called with a table, it returns the number representing 
		/// the date and time described by the table.</summary>
		/// <param name="table">Table representing the date and time</param>
		/// <returns>The time in system seconds. </returns>
		/// <remarks>by PapyRef</remarks>
		public static LuaResult time(LuaTable table)
		{
			TimeSpan ts;

			if (table == null)
			{
				// Returns the current time when called without arguments
				ts = DateTime.Now.Subtract(unixStartTime);
			}
			else
			{
				try
				{
					ts = datetime(table).Subtract(unixStartTime);
				}
				catch (Exception e)
				{
					return new LuaResult(null, e.Message);
				}
			}

			return new LuaResult(Convert.ToInt64(ts.TotalSeconds));
		} // func time

		/// <summary>Converts a time to a .net DateTime</summary>
		/// <param name="time"></param>
		/// <returns></returns>
		public static DateTime datetime(object time)
		{
			switch (time)
			{
				case LuaTable table:
					return new DateTime(
						table.ContainsKey("year") ? (int)table["year"] < 1970 ? 1970 : (int)table["year"] : 1970,
						table.ContainsKey("month") ? (int)table["month"] : 1,
						table.ContainsKey("day") ? (int)table["day"] : 1,
						table.ContainsKey("hour") ? (int)table["hour"] : 0,
						table.ContainsKey("min") ? (int)table["min"] : 0,
						table.ContainsKey("sec") ? (int)table["sec"] : 0,
						table.ContainsKey("isdst") ? (table.ContainsKey("isdst") == true) ? DateTimeKind.Local : DateTimeKind.Utc : DateTimeKind.Local
					);
				case LuaInteger seconds:
					return unixStartTime.AddSeconds(seconds.Value);
				case int i32:
					return unixStartTime.AddSeconds(i32);
				case long i64:
					return unixStartTime.AddSeconds(i64);
				case double d:
					return unixStartTime.AddSeconds(d);
				default:
					throw new ArgumentException();
			}
		} // func datetime

		/// <summary>Calculate the number of seconds between time t1 to time t2.</summary>
		/// <param name="t2">Higher bound of the time interval whose length is calculated.</param>
		/// <param name="t1">Lower bound of the time interval whose length is calculated. If this describes a time point later than end, the result is negative.</param>
		/// <returns>The number of seconds from time t1 to time t2. In other words, the result is t2 - t1.</returns>
		/// <remarks>by PapyRef</remarks>
		public static long difftime(object t2, object t1)
		{
			var time2 = Convert.ToInt64(t2 is LuaTable ? time((LuaTable)t2)[0] : t2);
			var time1 = Convert.ToInt64(t1 is LuaTable ? time((LuaTable)t1)[0] : t1);

			return time2 - time1;
		} // func difftime

		internal static ProcessStartInfo CreateProcessStartInfo(string command)
		{
			if (string.IsNullOrWhiteSpace(command))
				throw new ArgumentNullException(nameof(command));

			// NeoLua treats a quoted executable as a direct process invocation.
			command = command.Trim();
			if (command[0] == '"')
			{
				var pos = command.IndexOf('"', 1);
				return pos < 0
					? new ProcessStartInfo(command)
					: new ProcessStartInfo(command.Substring(1, pos - 1).Trim(), command.Substring(pos + 1).Trim());
			}

			if (OperatingSystem.IsWindows())
				return new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c " + command);

			// Pass the entire script as one argument so only the shell interprets its quotes.
			return new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", command } };
		}

		internal static LuaResult WaitForExit(Process process)
		{
			process.WaitForExit();
			var code = process.ExitCode;
			return new LuaResult(code == 0 ? true : null, "exit", code);
		}

		public static LuaResult execute(string command, Func<string, LuaResult> output, Func<string, LuaResult> error)
		{
			if (command == null)
				return new LuaResult(true);
			try
			{
				var psi = CreateProcessStartInfo(command);
				psi.RedirectStandardOutput = output != null;
				psi.RedirectStandardError = error != null;

				psi.UseShellExecute = !psi.RedirectStandardOutput && !psi.RedirectStandardError;
				psi.CreateNoWindow = !psi.UseShellExecute;

				using (var p = Process.Start(psi))
				{
					p.OutputDataReceived += (sender, e) => output.Invoke(e.Data);
					p.ErrorDataReceived += (sender, e) => error.Invoke(e.Data);
					p.EnableRaisingEvents = true;

					return WaitForExit(p);
				}
			}
			catch (Exception e)
			{
				return new LuaResult(null, e.Message);
			}
		} // func execute

		public static void exit(int code = 0, bool close = true)
			=> Environment.Exit(code);

		public static string getenv(string varname)
			=> Environment.GetEnvironmentVariable(varname);

		public static LuaResult remove(string filename)
		{
			try
			{
				File.Delete(filename);
				return new LuaResult(true);
			}
			catch (Exception e)
			{
				return new LuaResult(null, e.Message);
			}
		} // func remove

		public static LuaResult rename(string oldname, string newname)
		{
			try
			{
				File.Move(oldname, newname);
				return new LuaResult(true);
			}
			catch (Exception e)
			{
				return new LuaResult(null, e.Message);
			}
		} // func rename

		public static void setlocale()
			=> throw new NotImplementedException();

		public static string tmpname()
			=> Path.GetTempFileName();
	} // class LuaLibraryOS

	#endregion

	#region -- class LuaLibraryImplementTypes -----------------------------------------

	///// <summary></summary>
	//public sealed class LuaLibraryImplementTypes
	//{
	//	private readonly object threadLock = new object();
	//	private readonly Lua lua;

	//	private AssemblyBuilder assembly = null;
	//	private ModuleBuilder module = null;

	//	public LuaLibraryImplementTypes(Lua lua)
	//	{
	//		this.lua = lua;
	//	} // ctor

	//	private void CheckDynamicAssembly()
	//	{
	//		lock (threadLock)
	//		{
	//			if (assembly == null)
	//			{
	//				assembly = AppDomain.CurrentDomain.DefineDynamicAssembly(LuaDeskop.LuaDynamicName, AssemblyBuilderAccess.RunAndCollect);
	//				module = assembly.DefineDynamicModule("lua", true);
	//			}
	//		}
	//	} // proc CheckDynamicAssembly

	//	public LuaTable implement(params LuaType[] types)
	//	{
	//		if (types.Length == 0)
	//			return new LuaTable();

	//		// check if all tyoes are interfaces 
	//		foreach (var t in types)
	//		{
	//			if (t.Type == null)
	//				throw new ArgumentException(); // todo:
	//			if (!t.Type.IsInterface)
	//				throw new ArgumentException(); // todo:
	//		}

	//		CheckDynamicAssembly(); // create the dynamic assembly for the type implementations

	//		// define the new type or get it from cache
	//		var typeDefine = module.DefineType("test", TypeAttributes.NotPublic | TypeAttributes.Sealed, typeof(LuaTable)); // todo:

	//		foreach (var c in types)
	//		{
	//			var interfaceType = c.Type;
	//			typeDefine.AddInterfaceImplementation(interfaceType);
	//		}

	//		var methodDefine = typeDefine.DefineMethod("CompareTo", MethodAttributes.Public);


	//		var expr = Expression.Lambda(Expression.GetFuncType(new Type[] { typeof(object), typeof(object), typeof(int) }),
	//			Expression.Constant(42),
	//			"CompareTo",
	//			new ParameterExpression[] {
	//				Expression.Parameter(typeof(object)),
	//				Expression.Parameter(typeof(object))
	//			}
	//		);

	//		expr.CompileToMethod(methodDefine);

	//		var dynamicType = typeDefine.CreateType();

	//		return (LuaTable)Activator.CreateInstance(dynamicType);
	//	} // func implement
	//} // class LuaLibraryImplementTypes

	//	[TestMethod]
	//	public void ImplementInterface01()
	//	{
	//		using (var l = new Lua())
	//		{
	//			var t = new LuaLibraryImplementTypes(l);
	//			var table = t.implement(LuaType.GetType(typeof(System.Collections.IComparer)));

	//			var g = l.CreateEnvironment();
	//			g.SetMemberValue("t", table);
	//			g.DoChunk("function t:CompareTo(x, y) return 23; end;", "test");


	//			Assert.AreEqual(23, ((System.Collections.IComparer)table).Compare(1, 1));
	//		}
	//	}

	#endregion
}

#pragma warning restore IDE1006 // Naming Styles
