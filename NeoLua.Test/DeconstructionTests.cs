using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class DeconstructionTests : TestHelper
	{
		public sealed class Position<T>
		{
			public T Value { get; set; }
			internal void Deconstruct(out T x, out int y) => (x, y) = (Value, 2);
		}

		public interface IEntry { }
		public sealed class Entry : IEntry { }

		[TestMethod]
		public void NewRegistrationCanSupplyABetterReceiver()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["items"] = new[] { new Entry() };
			var code = lua.CompileChunk("for key, value in items do return key, value end", "late.lua", null);
			LuaType.RegisterMethodExtension(typeof(IEntry), typeof(DeconstructionTests), "Deconstruct");
			TestResult(code.Run(env), 1, 2);
			LuaType.RegisterMethodExtension(typeof(Entry), typeof(DeconstructionTests), "Deconstruct");
			TestResult(code.Run(env), 3, 4);
		}

		public static void Deconstruct(IEntry entry, out int a, out int b) => (a, b) = (1, 2);
		public static void Deconstruct(Entry entry, out int a, out int b) => (a, b) = (3, 4);

		public sealed class Ambiguous
		{
			public void Deconstruct(out int a, out int b) => (a, b) = (1, 2);
			public void Deconstruct(out string a, out int b) => (a, b) = ("a", 3);
		}

		public struct Counter
		{
			public int Value;
			public void Deconstruct(out int a, out int b) => (a, b) = (++Value, 2);
		}

		[TestMethod]
		public void CachedSelectionRespectsModuleAndGenericExtensions()
		{
			LuaType.RegisterTypeExtension(typeof(PositionExtensions));
			using var lua = new Lua();
			var code = lua.CompileChunk("for x, y in items do return x, y end", "module.lua", null);
			var own = lua.CreateEnvironment(typeof(Position<int>).Assembly);
			var guest = lua.CreateEnvironment();
			own["items"] = guest["items"] = new[] { new Position<int> { Value = 9 } };
			TestResult(code.Run(guest), 9, 3);
			TestResult(code.Run(own), 9, 2);
			TestResult(code.Run(guest), 9, 3);
		}

		[TestMethod]
		public void EquallyApplicableMethodsAreAmbiguous()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["items"] = new[] { new Ambiguous() };
			var result = env.DoChunk("return pcall(function() for a, b in items do end end)", "duplicates.lua");
			Assert.AreEqual(false, result[0]);
			StringAssert.Contains(((string)result[1]).ToLowerInvariant(), "ambiguous");
		}

		[TestMethod]
		public void MutableReceiverRequiresAnExistingMutableBox()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			object mutable = new Counter();
			env["boxes"] = new[] { mutable };
			env["values"] = new[] { new Counter() };
			var result = env.DoChunk("""
				local function read(items)
					for a, b in items do return a, b end
				end
				local ok = pcall(read, values)
				local a, b = read(boxes)
				return ok, a, b
				""", "counter.lua");
			TestResult(result, false, 1, 2);
			Assert.AreEqual(1, ((Counter)mutable).Value);
		}

		[TestMethod]
		public void TupleComponentsPreserveValueAndBoxSemantics()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			object mutable = new Counter();
			env["pairs"] = new[] { (new Counter(), mutable) };
			var result = env.DoChunk("""
				for a, b in pairs do
					local ok = pcall(function() a.Value = 3 end)
					b.Value = 5
					return ok, a.Value, b.Value
				end
				""", "components.lua");
			TestResult(result, false, 0, 5);
			Assert.AreEqual(5, ((Counter)mutable).Value);
		}

		[TestMethod]
		public void ReenteringTheLoopPreservesBorrowedResultsAndCapturedValues()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var borrowed = new LuaResult("lua", "iterator");
			env["first"] = new Func<object, object, LuaResult>((_, _) => borrowed);
			env["items"] = new[] { ("one", "first"), ("two", "second") };
			var result = env.DoChunk("""
				local read = {}
				for pass = 1, 4 do
					local source = pass % 2 == 1 and first or items
					for x, y in source do
						read[#read + 1] = function() return x .. y end
						if source == first then break end
					end
				end
				return read[1](), read[2](), read[3](), read[4](), read[5](), read[6]()
				""", "alternating.lua");
			TestResult(result, "luaiterator", "onefirst", "twosecond", "luaiterator", "onefirst", "twosecond");
			TestResult(borrowed, "lua", "iterator");
		}

		[TestMethod]
		[DataRow("for a, b in entries do assert(a == 1 and b == 2) end")]
		[DataRow("for a, b, c in triples do assert(c == 3) end")]
		public void AdjacentLoopsNeverReuseBorrowedOutputStorage(string loop)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var borrowed = new LuaResult("lua", "iterator");
			env["first"] = new Func<object, object, LuaResult>((_, _) => borrowed);
			env["entries"] = new[] { (1, 2) };
			env["triples"] = new[] { (1, 2, 3) };
			env.DoChunk($$"""
				for a, b in first do break end
				{{loop}}
				""", "adjacent.lua");
			TestResult(borrowed, "lua", "iterator");
		}

		[TestMethod]
		public void LongTuplesFlattenRestOnly()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["items"] = new object[] {
				(1, 2, 3, 4, 5, 6, 7, (8, 9)),
				Tuple.Create(1, 2, 3, 4, 5, 6, 7, Tuple.Create(8, 9))
			};
			TestResult(env.DoChunk("""
				local n = 0
				for a,b,c,d,e,f,g,h in items do
					n = n + a + g + h.Item1 + h.Item2
				end
				return n
				""", "long.lua"), 50);
		}
	}

	public static class PositionExtensions
	{
		public static void Deconstruct<T>(this DeconstructionTests.Position<T> value, out T x, out int y)
			=> (x, y) = (value.Value, 3);
	}
}
