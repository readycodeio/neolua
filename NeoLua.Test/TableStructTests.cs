using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;
using Point = LuaDLR.Test.SnapshotIdentityTests.Point;

namespace LuaDLR.Test
{
	[TestClass]
	public class TableStructTests
	{
		public sealed class HostTable : LuaTable
		{
			[LuaMember] public Point Position => new Point { X = 1 };
			[LuaMember] public static Point? Origin => new Point { X = 1 };
			[LuaMember] public Point Direct { get; set; } = new Point { X = 1 };
			[LuaMember] public object Box { get; set; } = new Point { X = 1 };
		}

		[TestMethod]
		[DataRow("h['Position']")]
		[DataRow("rawget(h, 'Position')")]
		[DataRow("h['Direct']")]
		[DataRow("rawget(h, 'Origin')")]
		public void ReflectedStructPropertiesStayReadonly(string source)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["h"] = new HostTable();
			var result = env.DoChunk($$"""
				local p = {{source}}
				local ok = pcall(function() p.X = 7 end)
				return ok, p.X, rawequal(p, h.Position)
				""", "read.lua");
			CollectionAssert.AreEqual(new object[] { false, 1, true }, result.Values);
		}

		[TestMethod]
		[DataRow("h.Box = p")]
		[DataRow("h['Box'] = p")]
		[DataRow("rawset(h, 'Box', p)")]
		public void OnlyWritableBoxesCanReachObjectSetters(string assignment)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["h"] = new HostTable();
			var result = env.DoChunk($$"""
				local function store(p) {{assignment}} end
				local original = h.Box
				local ok, err = pcall(store, h.Position)
				local unchanged = rawequal(original, h.Box)
				local edit = clone(h.Position)
				store(edit)
				return ok, err, unchanged, rawequal(edit, rawget(h, 'Box'))
				""", "write.lua");
			Assert.AreEqual(4, result.Count);
			Assert.AreEqual(false, result[0]);
			StringAssert.Contains((string)result[1], "clone");
			Assert.AreEqual(true, result[2]);
			Assert.AreEqual(true, result[3]);
		}

		[TestMethod]
		public void ReplacingAnEqualShadowValueKeepsTheNewBox()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new HostTable();
			env["h"] = host;
			var result = env.DoChunk("""
				h.Position = h.Position
				h.Position = h.Box
				return h.Position
				""", "shadow.lua");
			Assert.AreSame(host.Box, result[0]);
		}

		[TestMethod]
		[DataRow("clone(h.Position)")]
		[DataRow("h.Box")]
		public void BinaryMetamethodReceivesTheOriginalWritableBox(string source)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["h"] = new HostTable();
			var result = env.DoChunk($$"""
				local a = {{source}}
				local t = setmetatable({}, { __add = function(t, v) return v end })
				local p = t + a
				local ok = pcall(function() p.X = 7 end)
				return rawequal(a, p), ok, p.X, a.X
				""", "binary.lua");
			CollectionAssert.AreEqual(new object[] { true, true, 7, 7 }, result.Values);
		}

		[TestMethod]
		[DataRow("local _ = results + box")]
		[DataRow("local _ = args + box")]
		[DataRow("results.value = box")]
		[DataRow("args.value = box")]
		public void ForwardingToTheFirstTableKeepsTheOriginalBox(string operation)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var table = new LuaTable();
			object box = new Point { X = 1 };
			env["t"] = table;
			env["results"] = new LuaResult(table);
			env["args"] = new LuaVarArg(table);
			env["box"] = box;
			var result = env.DoChunk($$"""
				setmetatable(t, { __add = function(t, v) t.value = v end })
				{{operation}}
				return t.value
				""", "forward.lua");
			Assert.AreSame(box, result[0]);
		}
	}
}
