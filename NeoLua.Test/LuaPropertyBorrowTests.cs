using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaPropertyBorrowTests : TestHelper
	{
		public sealed class Holder
		{
			public LuaPropertyTests.Counter Counter;
			public ref readonly LuaPropertyTests.Counter ReadOnly => ref Counter;
			public Restricted Restricted;
			public int Open(int value) => value;
			[LuaProperty] public ViewSuspensionTests.View Open() => new();
			[LuaProperty] public ref LuaPropertyTests.Counter Borrow() => ref Counter;
		}

		public struct Restricted
		{
			public int Calls;
			[LuaProperty] internal int Hidden() => ++Calls;
			public int Plain() => ++Calls;
			[LuaProperty] public int Mixed() => ++Calls;
			public readonly int Mixed<T>() => 0;
			[LuaProperty] public LuaResult Pair() => new("item" + ++Calls, "last");
			[LuaProperty] public LuaResult Callbacks() => new(new Func<int>[] { () => 42 }, "last");
		}

		[TestMethod]
		[DataRow("h.Counter.Increment")]
		[DataRow("h.Counter:Increment()")]
		public void IncrementUpdatesTheFieldOnce(string read)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var holder = new Holder();
			env["h"] = holder;
			TestResult(env.DoChunk($"return {read}, h.Counter.Value", "borrow.lua"), 1, 1);
			Assert.AreEqual(1, holder.Counter.Value);
		}

		[TestMethod]
		public void ReadOnlyBorrowAllowsOnlyReadOnlyCalls()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var holder = new Holder();
			holder.Counter.Value = 7;
			env["h"] = holder;
			TestResult(env.DoChunk("""
				local ok = pcall(function() return h.ReadOnly.Increment end)
				return ok, h.ReadOnly.Current, h.Counter.Current
				""", "readonly.lua"), false, 7, 7);
		}

		[TestMethod]
		public void BorrowedReadsAdjustResultsForSingleAssignments()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["h"] = new Holder();
			TestResult(env.DoChunk("""
				local first = h.Restricted.Pair
				return first[0], h.Restricted.Pair
				""", "results.lua"), 'i', "item2", "last");
		}

		[TestMethod]
		[DataRow("h.Restricted.Pair[0]")]
		[DataRow("h.Restricted:Pair()[0]")]
		public void IndexingUsesTheFirstReturnedValue(string indexed)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["h"] = new Holder();
			TestResult(env.DoChunk($"return {indexed}, h.Restricted.Calls", "index.lua"), 'i', 1);
		}

		[TestMethod]
		public void IndexedCallUsesTheFirstReturnedValue()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["h"] = new Holder();
			TestResult(env.DoChunk("return h.Restricted.Callbacks[0]()", "callback.lua"), 42);
		}

		[TestMethod]
		public void BracketsOnMixedGroupsNeverInvokeTheOrdinaryOverload()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["h"] = new Holder();
			TestResult(env.DoChunk("""
				pcall(function() return h.Restricted.Mixed[clr.int] end)
				pcall(function() return h.Restricted.Mixed[clr.int](h.Restricted) end)
				return h.Restricted.Calls
				""", "brackets.lua"), 0);
		}

		[TestMethod]
		[DataRow("host.Open")]
		[DataRow("host:Open()")]
		public void DynamicReadsKeepStackOnlyResultsInScope(string read)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Holder();
			TestResult(env.DoChunk($"local v = {read} return v:Read()", "view.lua"), 23);
		}

		[TestMethod]
		[DataRow("host.Borrow")]
		[DataRow("host:Borrow()")]
		public void DynamicReadsPreserveRefResults(string read)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Holder();
			TestResult(env.DoChunk($"local v = {read} return v:Increment(), host.Counter.Value", "ref.lua"), 1, 1);
		}

		[TestMethod]
		public void BorrowedReadsRespectVisibilityAndRequireTheAttribute()
		{
			using var lua = new Lua();
			var owner = lua.CreateEnvironment(typeof(Holder).Assembly);
			var other = lua.CreateEnvironment();
			var holder = new Holder();
			owner["h"] = other["h"] = holder;
			var chunk = lua.CompileChunk("""
				local plain = pcall(function() return h.Restricted.Plain end)
				local hidden = pcall(function() return h.Restricted.Hidden end)
				return plain, hidden, h.Restricted.Calls
				""", "visibility.lua", null);
			TestResult(chunk.Run(owner), false, true, 1);
			TestResult(chunk.Run(other), false, false, 1);
		}
	}
}
