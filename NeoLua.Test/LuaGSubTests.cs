using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaGSubTests : TestHelper
	{
		[TestMethod]
		public void TemplateExpandsCapturesPositionsAndLiteralPercents()
			=> TestCode("""
				local a,n = ("abc"):gsub("()(.)(.)", "%3%2%1%%/%0")
				return a,n,string.gsub("ab", ".", "%1%0\0")
				""", "ba1%/abc", 1, "aa\0bb\0", 2);

		[TestMethod]
		public void AliasAcceptsExpandedArgumentsAndTrailingNilLimit()
			=> TestCode("""
				local g = string.gsub
				local function args() return 123, 2, 4.0, nil end
				return g(args())
				""", "14.03", 1);

		[TestMethod]
		public void EmptyMatchesSkipTheEndOfThePreviousMatch()
			=> TestCode("""
				local a,n = string.gsub("a b cd", " *", "-")
				local b,m = string.gsub("", "$", "-")
				return a,n,b,m,string.gsub("ab", "", "-")
				""", "-a-b-c-d-", 5, "-", 1, "-a-b-", 3);

		[TestMethod]
		public void OnlyTheFirstPositionIsTriedForAnchoredPatterns()
			=> TestCode("""
				local a,n = string.gsub("abc", "^.", "x")
				return a,n,string.gsub("abc", "^b", "x")
				""", "xbc", 1, "abc", 0);

		[TestMethod]
		public void LimitIsOptionalSignedAndExact()
			=> TestCode("""
				local g = string.gsub
				local a,n = g("ab", "%", "%", 0)
				local b,m = g("ab", ".", "x", -1)
				local c,k = g("ab", ".", 42, "1")
				return a,n,b,m,c,k,g("ab", ".", "x", 0x100000000)
				""", "ab", 0, "ab", 0, "42b", 1, "xx", 2);

		[TestMethod]
		public void TableUsesFirstCaptureOrWholeMatchAndRunsIndex()
			=> TestCode("""
				local t = setmetatable({a=false, b=2}, {__index=function(_,k) return k..k end})
				local a,n = string.gsub("abc", ".", t)
				return a,n,string.gsub("abc", "()(%a)", {"x",false,3})
				""", "a2cc", 3, "xb3", 3);

		[TestMethod]
		public void CallbackReceivesAllCapturesAndOnlyFirstResultIsUsed()
			=> TestCode("""
				local function replace(i,s,j)
				  assert(j-i == #s)
				  if i == 1 then return false,"ignored" end
				  if i == 2 then return nil,"ignored" end
				  return i, "ignored"
				end
				return string.gsub("abc", "()(%a)()", replace)
				""", "ab3", 3);

		[TestMethod]
		public void CallbackReceivesWholeMatchAndMayReturnNothing()
			=> TestCode("""
				local seen = ""
				local a,n = string.gsub("ab", ".", function(x) seen=seen..x end)
				return a,n,seen,string.gsub("ab", ".", string.upper)
				""", "ab", 2, "ab", "AB", 2);

		[TestMethod]
		public void CallbackCanReceiveAllThirtyTwoCaptures()
			=> TestCode("""
				local pattern = string.rep("()",32)
				return string.gsub("", pattern, function(...) return select("#", ...) end)
				""", "32", 1);

		[TestMethod]
		public void CallbackAndTableResultsAreLiteralText()
			=> TestCode("""
				local a,n = string.gsub("ab", ".", function() return "%0" end)
				return a,n,string.gsub("ab", ".", {a="%%",b="%2"})
				""", "%0%0", 2, "%%%2", 2);

		[TestMethod]
		public void MethodLimitRequiresAnInteger()
			=> TestCode("""
				return pcall(function() return ("abc"):gsub(".", "x", 1.5) end)
				""", false, "bad argument #3 to 'gsub' (number has no integer representation)");

		[TestMethod]
		public void CallbackCanReenterGSub()
			=> TestCode("""
				return string.gsub("ab:3 cd:4", "(%a+):(%d)", function(s,d)
				  return string.gsub(s, ".", d)
				end)
				""", "33 44", 2);

		[TestMethod]
		public void UnusedTemplateAndCaptureAreNotValidated()
			=> TestCode("""
				local a,n = string.gsub("abc", "x", "%9%")
				return a,n,string.gsub("a", "(a", "ok")
				""", "abc", 0, "ok", 1);

		[TestMethod]
		[DataRow("'a','.', '%x'", "invalid use of '%' in replacement string")]
		[DataRow("'a','.', '%'", "invalid use of '%' in replacement string")]
		[DataRow("'a','.', '%2'", "invalid capture index %2")]
		[DataRow("'a','(a', '%1'", "unfinished capture")]
		[DataRow("'a','.', {a={}}", "invalid replacement value (a table)")]
		[DataRow("'a','.', function() return true end", "invalid replacement value (a boolean)")]
		[DataRow("'a','.', function() error('stop',0) end", "stop")]
		[DataRow("false,'.','x'", "bad argument #1 to 'string.gsub' (string expected, got boolean)")]
		[DataRow("'a',nil,'x'", "bad argument #2 to 'string.gsub' (string expected, got nil)")]
		[DataRow("'a','.'", "bad argument #3 to 'string.gsub' (string/function/table expected, got no value)")]
		[DataRow("'a','.',nil", "bad argument #3 to 'string.gsub' (string/function/table expected, got nil)")]
		[DataRow("'a','.',false,0", "bad argument #3 to 'string.gsub' (string/function/table expected, got boolean)")]
		[DataRow("'a','.',false,1.5", "bad argument #4 to 'string.gsub' (number has no integer representation)")]
		[DataRow("'a','.','x',false", "bad argument #4 to 'string.gsub' (number expected, got boolean)")]
		[DataRow("'a','.','x','0b1'", "bad argument #4 to 'string.gsub' (number expected, got string)")]
		public void ErrorsMatchLua(string args, string error)
			=> TestCode($"return pcall(string.gsub, {args})", false, error);

		[TestMethod]
		public void NoChangesReturnTheInputString()
		{
			var input = new string('a', 100);
			var absent = input.gsub("b", "%");
			Assert.AreSame(input, absent[0]);
			Assert.AreEqual(0, absent[1]);
			var kept = input.gsub(".", new LuaTable());
			Assert.AreSame(input, kept[0]);
			Assert.AreEqual(100, kept[1]);
		}

		[TestMethod]
		[DoNotParallelize]
		public void ExplicitRegexModeRemainsAvailable()
		{
			var previous = LuaLibraryString.__TranslateRegEx;
			try
			{
				LuaLibraryString.__TranslateRegEx = false;
				TestCode(@"return string.gsub('a12b', [[(\d+)]], '<%1>')", "a<12>b", 1);
			}
			finally
			{
				LuaLibraryString.__TranslateRegEx = previous;
			}
		}
	}
}
