using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	public static class RowExtensions
	{
		public static TypedIterationTests.Rows.Cursor GetEnumerator(this TypedIterationTests.Query query)
			=> query.Rows.GetEnumerator();
	}

	[TestClass]
	public class TypedIterationTests
	{
		public ref struct Holder
		{
			public NativeViewTests.View Saved;
			public readonly Holder Copy => this;
			public NativeViewTests.View Value { set => Saved = value; }
			public NativeViewTests.View this[int key] { set => Saved = value; }
			public int this[NativeViewTests.View row]
			{
				get { Saved = row; return Saved.Value; }
				set { Saved = row; Saved.Value = value; }
			}
			public void Store(NativeViewTests.View row) => Saved = row;
			public readonly int Peek(scoped NativeViewTests.View row) => row.Value;
			public readonly int Read(NativeViewTests.View row) => row.Read();
		}

		[TestMethod]
		[DataRow("holder:Store(row)")]
		[DataRow("holder:Store(rows:Forward(row))")]
		[DataRow("holder.Copy:Store(row)")]
		[DataRow("holder:Store(row, 1)")]
		[DataRow("local n = 0 holder[row], n = 4, 2")]
		[DataRow("holder:set_Value(row)")]
		[DataRow("holder.Value = row")]
		[DataRow("holder.Saved = row")]
		[DataRow("holder[1] = row")]
		[DataRow("holder[row] = 4")]
		[DataRow("local n = holder[row]")]
		[DataRow("local copy : LuaDLR.Test.NativeViewTests.View = row holder:Store(copy)")]
		[DataRow("do holder:Store(row) end")]
		public void CannotKeepAnIterationViewInALongerLivedReceiver(string operation)
		{
			using var lua = new Lua();
			var error = Assert.ThrowsExactly<LuaParseException>(() => lua.CreateLambda<Action<Rows, Holder>>(
				"lifetime.lua", $"for row in rows do\n{operation}\nend", "rows", "holder"));
			Assert.AreEqual(2, error.Line);
			StringAssert.Contains(error.Message, "view");
		}

		[TestMethod]
		public void SafeUsesOfIterationViewsRemainLegal()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Rows, Holder, int>>("scope.lua", """
				for row in rows do
					local same : LuaDLR.Test.TypedIterationTests.Holder = holder
					row.Value = holder:Peek(row) + same:Read(row)
					return row.Value
				end
				return 0
				""", "rows", "holder");
			Assert.AreEqual(4, run(new Rows(), default));

			// Sharing a scope prevents escape but grants no write permission.
			var store = lua.CreateLambda<Action<Rows, Holder>>("store.lua", """
				for row in rows do
					local same = holder
					same:Store(row)
				end
				""", "rows", "holder");
			StringAssert.Contains(Assert.ThrowsExactly<LuaRuntimeException>(() => store(new Rows(), default)).Message, "immutable");
		}

		public readonly record struct Query(Rows Rows);

		[TestMethod]
		public void ExtensionEnumeratorPreservesViewsAndDisposes()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Action<Query>>("query.lua",
				"for row in query do row.Value = 7 break end", "query");
			var rows = new Rows();
			run(new Query(rows));
			CollectionAssert.AreEqual(new[] { 7, 4, 6 }, rows.Values);
			Assert.AreEqual(1, rows.Starts);
			Assert.AreEqual(1, rows.Closes);
		}

		public sealed class Rows
		{
			public readonly int[] Values = { 2, 4, 6 };
			public int Starts, Closes;
			public Cursor GetEnumerator()
			{
				Starts++;
				return new Cursor(this);
			}

			public ref struct Cursor(Rows rows)
			{
				private int index = -1;
				public bool MoveNext() => ++index < rows.Values.Length;
				public NativeViewTests.View Current => new(ref rows.Values[index]);
				public void Dispose() => rows.Closes++;
			}

			public NativeViewTests.View Forward(NativeViewTests.View value) => value;
			public void Fail() => throw new InvalidOperationException();
		}

		[TestMethod]
		[DataRow("")]
		[DataRow(" : LuaDLR.Test.NativeViewTests.View")]
		public void ViewsWriteThroughAndDispose(string hint)
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Rows, int, int>>("rows.lua", $$"""
				local last : int = 0
				for row{{hint}} in rows do
					row.Value = row.Value + delta
					last = row.Value
				end
				return last
				""", "rows", "delta");
			var rows = new Rows();
			Assert.AreEqual(9, run(rows, 3));
			CollectionAssert.AreEqual(new[] { 5, 7, 9 }, rows.Values);
			Assert.AreEqual(1, rows.Starts);
			Assert.AreEqual(1, rows.Closes);
		}

		[TestMethod]
		[DataRow("return row.Value")]
		[DataRow("break")]
		[DataRow("goto done")]
		[DataRow("rows:Fail()")]
		public void DisposeOnEarlyExit(string exit)
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Rows, int>>("exit.lua",
				$"for row in rows do {exit} end ::done:: return 2", "rows");
			var rows = new Rows();
			if (exit == "rows:Fail()")
				Assert.ThrowsExactly<InvalidOperationException>(() => run(rows));
			else
				Assert.AreEqual(2, run(rows));
			Assert.AreEqual(1, rows.Closes);
		}

		[TestMethod]
		public void ViewCannotBeCaptured()
		{
			using var lua = new Lua();
			Assert.ThrowsExactly<LuaParseException>(() => lua.CreateLambda<Func<Rows, LuaResult>>(
				"capture.lua", "for row in rows do return function() return row.Value end end", "rows"));
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void IntegerElementsDoNotAllocatePerItem(bool list)
		{
			if (list)
				CheckAllocation(new List<int>(new int[1024]) { 42 });
			else
			{
				var values = new int[1025];
				values[^1] = 42;
				CheckAllocation(values);
			}
		}

		private static void CheckAllocation<T>(T items)
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<T, int>>("read.lua",
				"local last : int = 0 for n in items do last = n end return last", "items");
			Assert.AreEqual(42, run(items));
			long start = GC.GetAllocatedBytesForCurrentThread();
			int last = run(items);
			long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
			Assert.AreEqual(42, last);
			Assert.IsTrue(bytes < 1024, $"Allocated {bytes} bytes");
		}

		[TestMethod]
		public void ListAssignmentChecksRawValueWhenALaterCallPinsTheDestination()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<List<double>, RefSyntaxTests.Host, int>>("pinned-loop.lua", """
				local x : int = 1
				local function assign() for n in items do x = n end end
				return host:Observe(ref x, ref x, assign)
				""", "items", "host");
			var host = new RefSyntaxTests.Host();
			var error = Assert.ThrowsExactly<LuaRuntimeException>(() => run(new List<double> { 3.5 }, host));
			StringAssert.Contains(error.Message, "type-pinned");
		}

		[TestMethod]
		public void ArrayWithCompatibleStorageKeepsItsActualElementType()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<int[], LuaResult>>("array.lua",
				"for n in items do return n end", "items");
			var items = (int[])(object)new uint[] { uint.MaxValue };
			Assert.AreEqual((object)uint.MaxValue, run(items)[0]);
		}

		[TestMethod]
		public void EachIterationHasItsOwnReassignableLocal()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<int[], LuaResult>>("capture.lua", """
				local f = {}
				for n in items do
					f[n] = function() return n end
					if n == 1 then n = "changed" end
				end
				return f[1](), f[2]()
				""", "items");
			CollectionAssert.AreEqual(new object[] { "changed", 2 }, run(new[] { 1, 2 }).Values);
		}

		[TestMethod]
		public void NullElementsDoNotStopTheLoop()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<List<string>, LuaResult>>("null.lua", """
				local count, found = 0, false
				for text in items do
					count = count + 1
					if text == nil then found = true end
				end
				return count, found
				""", "items");
			CollectionAssert.AreEqual(new object[] { 3, true }, run(new() { "a", null, "c" }).Values);
		}

		public sealed class AlternateList : List<int>, System.Collections.IEnumerable
		{
			System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()
				=> new object[] { "custom" }.GetEnumerator();
		}

		[TestMethod]
		public void DerivedListKeepsItsOwnIterator()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<List<int>, object>>("list.lua",
				"for n in items do return n end return nil", "items");
			Assert.AreEqual("custom", run(new AlternateList { 1 }));
		}

		[TestMethod]
		public void TypedElementsAreSnapshotsButObjectElementsAreAliases()
		{
			using var lua = new Lua();
			var snapshot = lua.CreateLambda<Action<SnapshotIdentityTests.Point[]>>(
				"value.lua", "for p in items do p.X = 9 end", "items");
			var alias = lua.CreateLambda<Action<object[]>>(
				"alias.lua", "for p in items do p.X = 9 end", "items");
			var value = new SnapshotIdentityTests.Point { X = 1 };
			Assert.ThrowsExactly<LuaRuntimeException>(() => snapshot(new[] { value }));
			object box = value;
			alias(new[] { box });
			Assert.AreEqual(9, ((SnapshotIdentityTests.Point)box).X);
		}

		[TestMethod]
		public void SuspensionFailsOnlyWhileEnumeratingRows()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var rows = new Rows();
			env["source"] = rows;
			var result = env.DoChunk("""
				local co = coroutine.create(function()
					local rows : LuaDLR.Test.TypedIterationTests.Rows = source
					local ok, message = pcall(function()
						for row in rows do coroutine.yield("unsafe") end
					end)
					coroutine.yield("released", ok, message)
					return true
				end)
				local ok, stage, success, message = coroutine.resume(co)
				return ok, stage, success, message, coroutine.resume(co)
				""", "yield.lua");
			CollectionAssert.AreEqual(new object[] { true, "released", false,
				"cannot yield while a view is in scope", true, true }, result.Values);
			Assert.AreEqual(1, rows.Closes);
		}

		public sealed class DynamicDisposal
		{
			public bool Closed;
			public Cursor GetEnumerator() => new OwnedCursor(this);
			public class Cursor
			{
				public int Current => throw new InvalidOperationException();
				public bool MoveNext() => true;
			}

			private sealed class OwnedCursor(DynamicDisposal owner) : Cursor, IDisposable
			{
				public void Dispose() => owner.Closed = true;
			}
		}

		[TestMethod]
		public void CurrentFailureDisposesRuntimeEnumerator()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Action<DynamicDisposal>>("current.lua", "for value in items do break end", "items");
			var items = new DynamicDisposal();
			Assert.ThrowsExactly<InvalidOperationException>(() => run(items));
			Assert.IsTrue(items.Closed);
		}

		[TestMethod]
		public void NativeRowsAllocateNoPerElementBoxes()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Rows, int, int>>("read.lua",
				"local last : int = 0 for row in rows do row.Value = delta last = row.Value end return last", "rows", "delta");
			var rows = new Rows();
			Assert.AreEqual(42, run(rows, 42));
			int last = 0;
			long before = GC.GetAllocatedBytesForCurrentThread();
			for (int i = 0; i < 128; i++)
				last = run(rows, i);
			long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
			Assert.AreEqual(127, last);
			Assert.IsTrue(bytes < 1024, $"Allocated {bytes} bytes");
		}

		[TestMethod]
		public void TypedStringUsesTheSameNullConversionAsAnUnknownSource()
		{
			using var lua = new Lua();
			const string script = "for text : string in items do return text end";
			var untyped = lua.CreateLambda<Func<object, LuaResult>>("unknown.lua", script, "items");
			var typed = lua.CreateLambda<Func<string[], LuaResult>>("typed.lua", script, "items");
			string[] values = { null };
			CollectionAssert.AreEqual(untyped(values).Values, typed(values).Values);
		}

		[TestMethod]
		[DataRow("object")]
		[DataRow("LuaDLR.Test.SnapshotIdentityTests.Point")]
		public void ViewCannotBeStoredInAnObjectLoopLocal(string type)
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Action<Rows>>(
				"convert.lua", $"for row : {type} in rows do break end", "rows");
			var rows = new Rows();
			var error = Assert.ThrowsExactly<LuaRuntimeException>(() => run(rows));
			if (type == "object")
				Assert.AreEqual("Cannot convert ref struct 'View' to 'object'. Consider implementing 'IBoxable' on 'View'.", error.Message);
			else
				StringAssert.Contains(error.Message, "view");
			Assert.AreEqual(1, rows.Closes);
		}

		[TestMethod]
		[DataRow("break")]
		[DataRow("goto done")]
		[DataRow("return n")]
		public void EarlyListExitKeepsTheCorrectBranchAndTarget(string exit)
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<List<int>, object>>("list.lua",
				$"local value for n in items do value = n {exit} end ::done:: return value", "items");
			Assert.AreEqual(2, run(new() { 2, 4 }));
			Assert.AreEqual("custom", run(new AlternateList { 1 }));
		}

		[TestMethod]
		public void TypedCallableStillWins()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<UnifiedForTests.DynamicIterator, int>>("call.lua",
				"for n in items do return n end return 0", "items");
			Assert.AreEqual(42, run(new()));
		}
	}
}
