using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaPatternTests : TestHelper
	{
		[TestMethod]
		public void FindReportsEmptyIntervalsAndOneNilOnFailure()
		{
			TestResult("".find(""), 1, 0);
			TestResult("ababa".find("^()(%a-)b()", 2), 2, 2, 2, "", 3);
			TestResult("a".find("()", -5), 1, 0, 1);
			TestResult("a".find("$", 2), 2, 1);
			TestResult("a".find("", 3), NullResult);
			TestResult("a".match("b"), NullResult);
			TestResult("a".find("b"), NullResult);
			TestResult("a".find("[", 1, true), NullResult);
			TestResult("a)".find(")"), 2, 2);
		}

		[TestMethod]
		public void ClassesUseCLocaleAndOrdinalRanges()
		{
			TestResult("_éΩ9".match("^(%W+)(%w+)$"), "_éΩ", "9");
			TestResult("]%-Ω".match("^[]%%%-Α-Ω]+$"), "]%-Ω");
			TestResult("\x80\xff".match("[\x80-\xff]+"), "\x80\xff");
			TestResult("\n\0".match("^.%z$"), "\n\0");
			TestResult("x\0ab".find("\0."), 2, 3);
			TestResult("a{2}".match("a{2}"), "a{2}");
		}

		[TestMethod]
		public void FrontierUsesSubjectBoundariesAndBalancedItemsDoNotCapture()
		{
			TestResult("a(b(c)d)".find("()%b()%f[%z]"), 2, 8, 2);
			TestResult("aa".find("^%f[a]", 2), NullResult);
			TestResult("ab".find("%f[^%z]"), 1, 0);
			TestResult("x\0\0\a\a".match("%b\0\a"), "\0\0\a\a");
			TestResult("x'abc'y'".match("%b''"), "'abc'");
		}

		[TestMethod]
		public void BacktrackingRestoresCapturesAndReferencesCompareText()
		{
			TestResult("aaa".match("^(a*)a%1$"), "a");
			TestResult("xx a\0a\0".match("()(.+)%2$"), 4, "a\0");
			TestResult("a".match("()%1"), NullResult);
			TestResult("ab".match("a?()ab"), 1);
		}

		[TestMethod]
		public void GmatchReturnsOneCallableAndSkipsAdjacentEmptyMatches()
		{
			TestCode("local it, extra = string.gmatch('aab', 'a*') return extra, it(), it(), it()", null, "aa", "");
			TestCode("local it = string.gmatch('x^a', '^()') return it()", 3);
			TestCode("local s = 0 for k in string.gmatch('11 21 31', '%d+', -4) do s = s + tonumber(k) end return s", 32);
			TestCode("local it = string.gmatch('', '()') return it(), it()", 1);
			TestCode("local it = string.gmatch('a', '', 3) return it()");
		}

		[TestMethod]
		[DataRow("(", "unfinished capture")]
		[DataRow(")", "invalid pattern capture")]
		[DataRow("(%1)", "invalid capture index %1")]
		[DataRow("%0", "invalid capture index %0")]
		[DataRow("%f", "missing '['")]
		[DataRow("%ba", "missing arguments")]
		[DataRow("%", "ends with '%'")]
		[DataRow("[^]", "missing ']'")]
		[DataRow("[a%]", "missing ']'")]
		public void MalformedPatternsRaiseLuaErrorsWhenReached(string pattern, string message)
		{
			TestResult("a".match("z" + pattern), NullResult);
			var error = Assert.ThrowsExactly<LuaRuntimeException>(() => "a".match(pattern));
			StringAssert.Contains(error.Message, message);
		}

		[TestMethod]
		public void LuaLimitsBoundRecursionButAllowLongLinearMatches()
		{
			var text = new string('a', 100000);
			Assert.AreEqual(text, text.match(text)[0]);
			Assert.AreEqual(32, "".match(String.Concat(Enumerable.Repeat("()", 32))).Values.Length);
			var captures = Assert.ThrowsExactly<LuaRuntimeException>(() => "".match(String.Concat(Enumerable.Repeat("()", 33))));
			StringAssert.Contains(captures.Message, "too many captures");
			TestResult(text.match(String.Concat(Enumerable.Repeat("a?", 199))), text[..199]);
			var depth = Assert.ThrowsExactly<LuaRuntimeException>(() => text.match(String.Concat(Enumerable.Repeat("a?", 200))));
			StringAssert.Contains(depth.Message, "pattern too complex");
		}

		[TestMethod, DoNotParallelize]
		public void ExplicitRegexModeUsesDotNetExpressions()
		{
			var previous = LuaLibraryString.__TranslateRegEx;
			try
			{
				LuaLibraryString.__TranslateRegEx = false;
				TestResult("aa".match("(a{2})"), "aa");
				TestResult("aa".find("a{2}"), 1, 2);
				TestCode("local s = '' for w in string.gmatch('aa', 'a{2}') do s = s .. w end return s", "aa");
			}
			finally
			{
				LuaLibraryString.__TranslateRegEx = previous;
			}
		}
	}
}
