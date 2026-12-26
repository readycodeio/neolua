using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class TableMultiplyTests : TestHelper
	{
		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void BothOperandOrdersKeepArgumentsAndReturnOnlyOneValue(bool typed)
		{
			using var lua = new Lua();
			var chunk = lua.CompileChunk("""
				setmetatable(v, {__mul=function(a,b)
					if a == v then return b + a.x, 'extra' end
					return a * b.x, 'extra'
				end})
				return v * 4, 4 * v, n * v
				""", "multiply.lua", null, new("v", typed ? typeof(LuaTable) : typeof(object)),
				new("n", typed ? typeof(int) : typeof(object)));
			TestResult(lua.CreateEnvironment().DoChunk(chunk, new LuaTable { ["x"] = 3 }, 5), 7, 12, 15);
		}

		[TestMethod]
		public void LeftHandlerWinsUntilRemovedAndRawLookupIgnoresIndex()
			=> TestCode("""
				local mt = setmetatable({__mul=function() return 'left' end},
				                        {__index=function() error('not raw') end})
				local x = setmetatable({name='x'}, mt)
				local y = setmetatable({name='y'}, {__mul=function(a,b) return a.name .. b.name end})
				local function product() return x * y end
				local left = product()
				mt.__mul = nil
				local right = product()
				mt.__mul = false
				return left, right, pcall(product) == false
				""", "left", "xy", true);

		[TestMethod]
		public void NonNumericLeftOperandsReachRightHandlerUnchanged()
			=> TestCode("""
				local t = setmetatable({}, {__mul=function(a,b) return type(a) end})
				local function product(a) return a * t end
				return product('4'), product(false), product({}), product(nil)
				""", "string", "boolean", "table", "nil");

		[TestMethod]
		public void NoHandlerResultStillProducesOneNil()
			=> TestCode("""
				local v = setmetatable({}, {__mul=function() end})
				return select('#', 4 * v), v * 4
				""", 1, null);

		public sealed class Host
		{
			public static string operator *(Host host, LuaTable table) => "host";
		}

		[TestMethod]
		public void ClrOperatorStillPrecedesRightTableFallback()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			TestResult(env.DoChunk("""
				local t = setmetatable({}, {__mul=function() return 'table' end})
				return host * t
				""", "host.lua"), "host");
		}
	}
}
