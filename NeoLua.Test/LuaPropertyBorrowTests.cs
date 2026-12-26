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
		}

		public struct Restricted
		{
			public int Calls;
			[LuaProperty] internal int Hidden() => ++Calls;
			public int Plain() => ++Calls;
			[LuaProperty] public LuaResult Pair() => new("item" + ++Calls, "last");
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
