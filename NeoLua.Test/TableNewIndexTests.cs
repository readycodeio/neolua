using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class TableNewIndexTests : TestHelper
	{
		[TestMethod]
		[DataRow("'name'")]
		[DataRow("1")]
		[DataRow("3")]
		[DataRow("1000000")]
		[DataRow("0")]
		[DataRow("-1.0")]
		[DataRow("math.maxinteger")]
		[DataRow("1.5")]
		[DataRow("false")]
		[DataRow("{}")]
		public void OnlyOrdinaryMissingWritesAreForwarded(string key)
			=> TestCode($$"""
				local k, dst = {{key}}, {}
				local t = setmetatable({[k] = false}, {__newindex = dst})
				t[k] = 4
				local updated = rawget(t,k)
				t[k] = nil
				local skipped = rawget(dst,k)
				t[k] = 7
				local forwarded, original = rawget(dst,k), rawget(t,k)
				rawset(t,k,8)
				local direct = rawget(t,k)
				rawset(t,k,nil)
				t[k] = nil
				return updated, skipped, forwarded, original, direct, rawget(dst,k) == nil
				""", 4, null, 7, null, 8, true);

		[TestMethod]
		public void CallableTableReceivesAssignmentWithoutBeingCalled()
			=> TestCode("""
				local dst = setmetatable({}, {__call = function() error('called') end})
				local t = setmetatable({}, {__newindex = dst})
				t.name = 42
				return dst.name, rawget(t,'name') == nil
				""", 42, true);

		[TestMethod]
		public void LookupOfHandlerAndDestinationKeyIsRaw()
			=> TestCode("""
				local function fail() error('unexpected lookup') end
				local mt = setmetatable({__index = fail}, {__index = fail})
				local dst = setmetatable({}, mt)
				local t = setmetatable({}, {__newindex = dst})
				t.name = 42
				return rawget(dst,'name'), rawget(t,'name') == nil
				""", 42, true);

		[TestMethod]
		public void ChainStopsAtAnExistingKeyEvenWhenItsValueIsFalse()
			=> TestCode("""
				local last = {}
				local mid = setmetatable({a=false}, {__newindex = last})
				local t = setmetatable({}, {__newindex = mid})
				t.a = 1
				t.b = 2
				return mid.a, rawget(mid,'b'), last.b, last.a, next(t) == nil
				""", 1, null, 2, null, true);

		[TestMethod]
		[DataRow("1.0", "float")]
		[DataRow("nil", "nil")]
		[DataRow("0/0", "float")]
		public void FunctionAtEndReceivesItsOwnTableAndOriginalArguments(string key, string kind)
			=> TestCode($$"""
				local dst, receiver, seen, argc, value = {}, nil, nil, nil, 1
				setmetatable(dst, {__newindex = function(...)
					argc = select('#',...)
					local t,k,v = ...
					receiver, seen, value = t, math.type(k) or type(k), v
				end})
				local t = setmetatable({}, {__newindex = dst})
				t[{{key}}] = nil
				return rawequal(receiver,dst), argc, seen, value
				""", true, 3, kind, null);

		[TestMethod]
		[DataRow("{}")]
		[DataRow("setmetatable({}, {__newindex = {}})")]
		[DataRow("setmetatable({}, {__newindex = setmetatable({}, {__index = {}})})")]
		public void UnhandledNilKeyRaisesLuaError(string table)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var error = Assert.ThrowsExactly<LuaRuntimeException>(() =>
				env.DoChunk($"local t = {table}; t[nil] = 4", "nil-key.lua"));
			Assert.AreEqual("table index is nil", error.Message);
		}

		[TestMethod]
		public void RawHostWriteStillRejectsNullKey()
		{
			var t = new LuaTable();
			Assert.ThrowsExactly<System.ArgumentNullException>(() => t.SetValue((object)null, 4, rawSet: true));
		}

		[TestMethod]
		public void HandlerCanReenterAndPropagateTheOriginalError()
			=> TestCode("""
				local t, reason, dst = {}, {}, {}
				setmetatable(t, {__newindex = dst})
				setmetatable(dst, {__newindex = function(self, k, v)
					if k == 'outer' then t.inner = v; error(reason,0) end
					rawset(self,k,v)
				end})
				local ok,e = pcall(function() t.outer = 42 end)
				return ok, rawequal(e,reason), dst.inner, next(t) == nil
				""", false, true, 42, true);

		[TestMethod]
		[DataRow("false", "boolean")]
		[DataRow("42", "number")]
		[DataRow("'value'", "string")]
		public void InvalidHandlerReportsIndexError(string handler, string kind)
			=> TestCode($$"""
				local t = setmetatable({}, {__newindex = {{handler}}})
				local ok,e = pcall(function() t.name = 1 end)
				return ok, not ok and string.find(e,"attempt to index a {{kind}} value",1,true) ~= nil, rawget(t,'name') == nil
				""", false, true, true);

		private sealed class HostDestination : LuaTable
		{
			protected override bool OnNewIndex(object key, object value)
			{
				SetValue("received", value, rawSet: true);
				return true;
			}
		}

		[TestMethod]
		public void ForwardingToHostDestinationUsesItsOrdinarySetter()
		{
			var sink = new HostDestination();
			var t = new LuaTable { MetaTable = new LuaTable { ["__newindex"] = sink } };
			t["name"] = 42;
			Assert.AreEqual(42, sink["received"]);
			Assert.IsNull(sink["name"]);
			Assert.IsNull(t["name"]);
		}

		[TestMethod]
		public void TableCycleRaisesCatchableErrorAndLeavesNoStateBehind()
			=> TestCode("""
				local a,b = {},{}
				setmetatable(a, {__newindex = b})
				setmetatable(b, {__newindex = a})
				local ok,e = pcall(function() a.x = 1 end)
				setmetatable(b,nil)
				a.y = 2
				return ok, string.find(e,"'__newindex' chain too long",1,true) ~= nil, next(a) == nil, b.x, b.y
				""", false, true, true, null, 2);
	}
}
