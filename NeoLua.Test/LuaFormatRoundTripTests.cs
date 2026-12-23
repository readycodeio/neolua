using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaFormatRoundTripTests : TestHelper
	{
		[TestMethod]
		public void MissingRawFieldIsOneNilArgument()
			=> TestCode("""
				local t = {}
				return select("#",rawget(t,"x")), tostring(rawget(t,"x")), string.format("%s",rawget(t,"x"))
				""", 1, "nil", "nil");

		[TestMethod]
		public void FixedDecimalsReadBackAtTheOriginalPrecision()
			=> TestCode("""
				local large = -(10^38)
				return tonumber(string.format("%f", 10.3)) == 10.3,
				       tonumber(string.format("%.99f", large)) == large,
				       tonumber("0.1000000000000000055511151231257827021181583404541015625") == 0.1
				""", true, true, true);

		[TestMethod]
		public void DecimalParsingRejectsNonLuaNumberForms()
			=> TestCode("""
				return tonumber("nan"), tonumber("Infinity"), tonumber("1.0\0"),
				       tonumber("0b10"), tonumber("0o77"), tonumber(".5e+1")
				""", null, null, null, null, null, 5.0);

		[TestMethod]
		public void PointerFormattingUsesObjectIdentityEvenWithCustomText()
			=> TestCode("""
				local a = setmetatable({}, {__tostring=function() return "custom" end})
				local b = {}
				local id = string.format("%p", a)
				return id ~= "(null)" and id ~= "custom", id == string.format("%p", a),
				       id ~= string.format("%p", b), string.format("%p",print) ~= string.format("%p",assert)
				""", true, true, true, true);

		[TestMethod]
		public void PointerFormattingPadsNullValuesAndRejectsPrecision()
			=> TestCode("""
				local ok = pcall(string.format, "%.1p", {})
				return string.format("%8p|%-7p|%p", nil, false, 1.0), ok
				""", "  (null)|(null) |(null)", false);

		[TestMethod]
		public void MainThreadHasAStableNonResumableIdentity()
			=> TestCode("""
				local main, ismain = coroutine.running()
				local res = coroutine.resume(main)
				local co = coroutine.create(function()
				    local thread, flag = coroutine.running()
				    return thread ~= main and not flag and coroutine.status(main) == "normal"
				end)
				local ok, other = coroutine.resume(co)
				return type(main), ismain, coroutine.status(main), main == coroutine.running(),
				       string.format("%p",main) ~= "(null)", res, ok, other
				""", "thread", true, "running", true, true, false, true, true);

		[TestMethod]
		public void MainThreadBelongsToTheEnvironment()
		{
			using var runtime = new Lua();
			var first = runtime.CreateEnvironment<LuaGlobal>();
			var second = runtime.CreateEnvironment<LuaGlobal>();
			var main = first.DoChunk("return coroutine.running()", "first")[0];
			Assert.IsNotNull(main);
			Assert.AreSame(main, first.DoChunk("return coroutine.running()", "again")[0]);
			Assert.AreNotSame(main, second.DoChunk("return coroutine.running()", "second")[0]);
		}
	}
}
