using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaBytePatternTests : TestHelper
	{
		[TestMethod]
		public void FindReportsByteOffsetsAndMatchesInsideACharacter()
		{
			TestResult("é😀".find("😀"), 3, 6);
			TestResult("é😀".find("\udca9", 1, true), 2, 2);
			TestResult("αβ".find("()(%W)()", -1), 4, 4, 4, "\udcb2", 5);
		}

		[TestMethod]
		public void MatchDecodesCompleteAndPartialCaptures()
		{
			TestResult("é".match("."), "\udcc3");
			TestResult("éé".match("^(..)%1$"), "é");
			TestResult("é".match("^([\udcc3])([\udca9])$"), "\udcc3", "\udca9");
			TestResult("é".match("é", 2), NullResult);
		}

		[TestMethod]
		public void GmatchSplitsACharacterIntoIndividualBytes()
		{
			var next = (Func<object, object, LuaResult>)"é".gmatch("()(.)")[0];
			TestResult(next(null, null), 1, "\udcc3");
			TestResult(next(null, null), 2, "\udca9");
			TestResult(next(null, null));
		}

		[TestMethod]
		public void GsubUsesBytesForEmptyMatchesAndForCaptures()
		{
			TestResult("é".gsub("", "|"), "|\udcc3|\udca9|", 3);
			TestResult("é".gsub("(.)(.)", "%2%1"), "\udca9\udcc3", 1);
			TestResult("é".gsub(".", "%0"), "é", 2);
		}

		[TestMethod]
		public void GsubCallbacksReceiveLuaStringsAndCanRepairBrokenBytes()
		{
			TestResult("é".gsub(".", (Func<string, string>)(v => v == "\udcc3" ? "A" : "B")), "AB", 2);
			TestResult("\udcc3x".gsub("x", (Func<string, string>)(_ => "\udca9")), "é", 1);
			TestResult("é".gsub(".", new LuaTable { ["\udcc3"] = "!" }), "!\udca9", 2);
		}
	}
}
