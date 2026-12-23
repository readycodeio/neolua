using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class TablePackTests : TestHelper
	{
		[TestMethod]
		public void EmptyAndSingleNilHaveDifferentCounts()
			=> TestCode("return table.pack().n, table.pack(nil).n", 0, 1);

		[TestMethod]
		public void DirectArgumentsRetainNilPositions()
			=> TestCode("""
				local t = table.pack("left", nil, "right", nil)
				return t.n, t[1], t[2], t[3], t[4]
				""", 4, "left", null, "right", null);

		[TestMethod]
		public void OnlyFinalCallExpands()
			=> TestCode("""
				local function f() return false, nil end
				local pack = table.pack
				local t = pack(f(), 2, f())
				return t.n, t[1], t[2], t[3], t[4]
				""", 4, false, 2, false, null);

		[TestMethod]
		public void ClrArraysAreSingleLuaArguments()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var objects = new object[] { "a", "b" };
			var numbers = new int[] { 1, 2 };
			env["objects"] = objects;
			env["numbers"] = numbers;
			TestResult(env.DoChunk("""
				local a = table.pack(objects)
				local b = table.pack(numbers)
				return a.n, a[1], b.n, b[1]
				""", "arrays.lua"), 1, objects, 1, numbers);
		}

		[TestMethod]
		public void ClrOverloadsPackArrayElements()
		{
			var objects = LuaTable.pack(new object[] { "a", null });
			var numbers = LuaTable.pack<int>(new int[] { 1, 2 });
			Assert.AreEqual(2, objects["n"]);
			Assert.AreEqual("a", objects[1]);
			Assert.IsNull(objects[2]);
			Assert.AreEqual(2, numbers["n"]);
			Assert.AreEqual(1, numbers[1]);
			Assert.AreEqual(2, numbers[2]);
		}

		[TestMethod]
		public void DictionaryCountIncludesNonNilValuesAcrossHoles()
		{
			var t = LuaTable.pack(new object[] { "alpha", null, "beta", null });
			var entries = (IDictionary<object, object>)t;
			Assert.AreEqual(3, entries.Count);
			Assert.AreEqual(1, t.Length);
			t[1] = t[3] = null;
			Assert.AreEqual(1, entries.Count);
			Assert.AreEqual(4, t["n"]);
		}

		[TestMethod]
		public void FullArrayHasNoTerminalNilSlot()
		{
			var values = new object[32];
			System.Array.Fill(values, true);
			var t = LuaTable.pack(values);
			Assert.AreEqual(32, t.Length);
			Assert.AreEqual(32, t["n"]);
			Assert.AreEqual(true, t[32]);
		}
	}
}
