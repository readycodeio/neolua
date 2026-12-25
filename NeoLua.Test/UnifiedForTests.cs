using System;
using System.Collections;
using System.Dynamic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class UnifiedForTests : TestHelper
	{
		public sealed class Sequence : IEnumerable
		{
			public int Starts, Closes;
			public MutableSequence Source => new MutableSequence();
			public int[] Numbers() => new[] { 1, 2, 3 };
			public object[] Objects() => new object[] { 1, 2, 3 };

			public string Failure;
			public int Reads;

			public IEnumerator GetEnumerator()
			{
				Starts++;
				return new Cursor(this);
			}

			private sealed class Cursor(Sequence owner) : IEnumerator, IDisposable
			{
				private int index;

				public bool MoveNext()
					=> owner.Failure == "MoveNext" ? throw new InvalidOperationException("MoveNext failed") : ++index <= 3;

				public object Current
				{
					get
					{
						owner.Reads++;
						if (owner.Failure == "Current")
							throw new InvalidOperationException("Current failed");
						return index switch { 1 => "a", 2 => null, 3 => "c", _ => throw new InvalidOperationException() };
					}
				}

				public void Reset() => throw new NotSupportedException();
				public void Dispose() => owner.Closes++;
			}
		}

		public class DynamicSequence : DynamicObject, IEnumerable
		{
			public IEnumerator GetEnumerator() => new[] { 10, 20 }.GetEnumerator();
		}

		public sealed class DynamicIterator : DynamicSequence
		{
			public override bool TryInvoke(InvokeBinder binder, object[] args, out object result)
			{
				result = args[1] == null ? 42 : null;
				return true;
			}
		}

		public struct MutableSequence : IEnumerable
		{
			public int Iterations;

			public IEnumerator GetEnumerator()
			{
				Iterations++;
				return Array.Empty<int>().GetEnumerator();
			}
		}

		[TestMethod]
		public void DoesNotMutateSnapshotWhenGettingEnumerator()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Sequence();
			var result = env.DoChunk("""
				local source = host.Source
				local editable = clone(source)
				for item in source do end
				for item in editable do end
				return source.Iterations, editable.Iterations
				""", "snapshot.lua");
			CollectionAssert.AreEqual(new object[] { 0, 1 }, result.Values);
		}

		[TestMethod]
		public void DeconstructsTupleWithNilFirstElementAndCapturesBothLocals()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["pairsFromClr"] = new (string, int)[] { (null, 1), ("x", 2) };
			var result = env.DoChunk("""
				local values = {}
				for name, i : int in pairsFromClr do
					values[i] = function() return name, i end
				end
				local a, b = values[1]()
				return a, b, values[2]()
				""", "tuples.lua");
			CollectionAssert.AreEqual(new object[] { null, 1, "x", 2 }, result.Values);
		}

		[TestMethod]
		public void DisposesAfterFailedDeconstruction()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var items = new Sequence();
			env["items"] = items;
			var result = env.DoChunk("""
				return pcall(function() for a, b in items do end end)
				""", "bad-tuple.lua");
			Assert.AreEqual(false, result[0]);
			Assert.AreEqual(1, items.Starts);
			Assert.AreEqual(1, items.Closes);
		}

		[TestMethod]
		[DataRow("items:Objects()")]
		[DataRow("objects")]
		[DataRow("typed:Objects()")]
		public void HandlesObjectArraysAsCollections(string expression)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var items = new Sequence();
			env["items"] = items;
			env["objects"] = items.Objects();
			var result = env.DoChunk($$"""
				local typed : LuaDLR.Test.UnifiedForTests.Sequence = items
				local total = 0
				for n in {{expression}} do total = total + n end
				return total
				""", "array.lua");
			Assert.AreEqual(6, result[0]);
		}

		[TestMethod]
		public void EnumeratesExpandoObject()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			dynamic data = new ExpandoObject();
			data.Name = "a";
			env["data"] = data;
			var result = env.DoChunk("""
				for pair in data do return pair.Key, pair.Value end
				""", "expando.lua");
			CollectionAssert.AreEqual(new object[] { "Name", "a" }, result.Values);
		}

		[TestMethod]
		public void PrefersDynamicInvocationOnlyWhenSupported()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["iterator"] = new DynamicIterator();
			env["collection"] = new DynamicSequence();
			var result = env.DoChunk("""
				local function sum(items)
					local total = 0
					for n in items do total = total + n end
					return total
				end
				return sum(iterator), sum(collection)
				""", "dynamic.lua");
			CollectionAssert.AreEqual(new object[] { 42, 30 }, result.Values);
		}

		[TestMethod]
		public void EnumeratesOnceAndCapturesEachElementIncludingNil()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var items = new Sequence();
			env["items"] = items;
			var result = env.DoChunk("""
				local n, calls, values = 0, 0, {}
				local function factory() calls = calls + 1 return items end
				for item in factory() do
					n = n + 1
					values[n] = function() return item end
				end
				return calls, n, values[1](), values[2](), values[3]()
				""", "collection.lua");
			CollectionAssert.AreEqual(new object[] { 1, 3, "a", null, "c" }, result.Values);
			Assert.AreEqual(3, items.Reads);
			Assert.AreEqual(1, items.Starts);
			Assert.AreEqual(1, items.Closes);
		}

		[TestMethod]
		[DataRow("MoveNext")]
		[DataRow("Current")]
		public void DisposesAfterEnumeratorFailure(string failure)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var items = new Sequence { Failure = failure };
			env["items"] = items;
			var result = env.DoChunk("""
				return pcall(function() for item in items do break end end)
				""", "enumerator.lua");
			Assert.AreEqual(false, result[0]);
			Assert.AreEqual(1, items.Starts);
			Assert.AreEqual(1, items.Closes);
		}

		[TestMethod]
		[DataRow("break", true)]
		[DataRow("return", true)]
		[DataRow("goto done", true)]
		[DataRow("error('stop')", false)]
		public void DisposesOnEarlyExit(string exit, bool succeeds)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var items = new Sequence();
			env["items"] = items;
			var result = env.DoChunk($$"""
				return pcall(function()
					for item in items do {{exit}} end
					::done::
				end)
				""", "exit.lua");
			Assert.AreEqual(succeeds, result[0]);
			Assert.AreEqual(1, items.Starts);
			Assert.AreEqual(1, items.Closes);
		}

		[TestMethod]
		public void AcceptsTypedVariableAndArrayFromClrCall()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["items"] = new Sequence();
			var result = env.DoChunk("""
				local total = 0
				for n : int in items:Numbers() do total = total + n end
				return total
				""", "typed.lua");
			Assert.AreEqual(6, result[0]);
		}

		[TestMethod]
		[DataRow("a in items, nil")]
		[DataRow("a in factory()")]
		[DataRow("a in {1, 2}")]
		[DataRow("a in 'abc'")]
		public void DoesNotEnumerateLuaValuesOrIteratorTuples(string header)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var items = new Sequence();
			env["items"] = items;
			var result = env.DoChunk($$"""
				local function factory() return items, nil end
				return pcall(function() for {{header}} do end end)
				""", "iterator.lua");
			Assert.AreEqual(false, result[0]);
			Assert.AreEqual(0, items.Starts);
		}

		[TestMethod]
		public void CallsCallableTableAsIterator()
			=> TestCode("""
				local iterator = setmetatable({10, 20}, {
					__call = function(_, state, previous)
						if previous == nil then return 42 end
					end
				})
				local total = 0
				for n in iterator do total = total + n end
				return total
				""", 42);
	}
}
