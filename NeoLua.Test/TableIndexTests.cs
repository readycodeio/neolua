using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class TableIndexTests : TestHelper
	{
		[TestMethod]
		public void ConcatLimitsRedirectsEvenWhenTheLastTableHasTheKey()
			=> TestCode("""
				local t = {"last"}
				for i=1,2000 do t = setmetatable({}, {__index=t}) end
				local last = t[1]
				t = setmetatable({}, {__index=t})
				return last, pcall(table.concat, t, "", 1, 1)
				""", "last", false, "'__index' chain too long; possible loop");

		[TestMethod]
		public void LookupDoesNotInheritTheMetatablesOwnIndexHandler()
			=> TestCode("""
				local mt = setmetatable({}, {__index={__index={1}}})
				local t = setmetatable({}, mt)
				return t[1] == nil, pcall(table.concat, t, "", 1, 1)
				""", true, false, "invalid value (nil) at index 1 in table for 'concat'");

		[TestMethod]
		[DataRow("false", "boolean")]
		[DataRow("42", "number")]
		public void InvalidIndexHandlerRaisesACatchableError(string handler, string kind)
			=> TestCode($$"""
				local t = setmetatable({}, {__index={{handler}}})
				return pcall(table.concat, t, "", 1, 1)
				""", false, $"attempt to index a {kind} value");

		[TestMethod]
		public void FunctionAtEndCanStartAnIndependentLookup()
			=> TestCode("""
				local dst = {[2]="value"}
				local t = dst
				for i=1,1100 do t = setmetatable({}, {__index=t}) end
				setmetatable(dst, {__index=function(self,k)
					assert(rawequal(self,dst) and k == 1)
					return t[2], "ignored"
				end})
				return table.concat(t, "", 1, 1)
				""", "value");

		[TestMethod]
		public void SelfRedirectRaisesACatchableErrorAndLeavesNoStateBehind()
			=> TestCode("""
				local t = {}
				setmetatable(t, {__index=t})
				local ok,e = pcall(table.concat, t, "", 1, 1)
				setmetatable(t, {__index={"done"}})
				return ok,e,table.concat(t, "", 1, 1)
				""", false, "'__index' chain too long; possible loop", "done");

		private sealed class HostSource : LuaTable
		{
			protected override object OnIndex(object key) => "host";
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void RedirectsPreserveHostLookupOverrides(bool withMetatable)
		{
			var source = new HostSource { [1] = "stored" };
			if (withMetatable)
				source.MetaTable = new LuaTable { ["__index"] = new LuaTable { [2] = "fallback" } };
			var t = new LuaTable { MetaTable = new LuaTable { ["__index"] = source } };
			Assert.AreEqual("stored,host", LuaTable.concat(t, ",", 1, 2));
		}
	}
}
