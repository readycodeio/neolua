using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;
using View = LuaDLR.Test.NativeViewTests.View;
using Point = LuaDLR.Test.SnapshotIdentityTests.Point;

namespace LuaDLR.Test
{
	[TestClass]
	public class ScopedDeconstructionTests
	{
		public sealed class Rows
		{
			public readonly int[] Values = { 2, 4 };
			public int Reads, Splits, Closes;
			public Cursor GetEnumerator() => new(this);

			public ref struct Cursor(Rows rows)
			{
				private int index = -1;
				public bool MoveNext() => ++index < rows.Values.Length;
				public Row Current { get { rows.Reads++; return new(rows, index); } }
				public void Dispose() => rows.Closes++;
			}
		}

		public readonly ref struct Row(Rows rows, int index)
		{
			public int Value => rows.Values[index];
			public void Deconstruct(out View view, out int number)
			{
				rows.Splits++;
				view = new(ref rows.Values[index]);
				number = index + 1;
			}

			public void Deconstruct(out Point point, out int number, out View view)
			{
				Deconstruct(out view, out number);
				point = new Point { X = Value };
			}

			private void Deconstruct(out int a, out int b, out int c, out int d, out int e)
				=> throw new InvalidOperationException();

			internal void Deconstruct(out View view, out int number, out int x, out int y, out int z, out int w)
				=> throw new InvalidOperationException();

			internal void Deconstruct(out View view, out int number, out int x, out int y)
			{
				Deconstruct(out view, out number);
				x = 10;
				y = 20;
			}
		}

		[TestMethod]
		[DataRow("view, n")]
		[DataRow("view : LuaDLR.Test.NativeViewTests.View, n : int")]
		public void DeconstructOncePerRowAndKeepActualStorage(string names)
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Action<Rows>>("write.lua",
				$"for {names} in rows do view.Value = view.Value + n end", "rows");
			var rows = new Rows();
			run(rows);
			CollectionAssert.AreEqual(new[] { 3, 6 }, rows.Values);
			Assert.AreEqual(2, rows.Reads);
			Assert.AreEqual(2, rows.Splits);
			Assert.AreEqual(1, rows.Closes);
		}

		public delegate void WithView(Rows rows, ref View other);

		[TestMethod]
		public void CallerReferenceDoesNotChangeTheDeconstructionDestination()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<WithView>("reference.lua",
				"for view, n in rows do view.Value = other.Value + n end", "rows", "other");
			var rows = new Rows();
			int value = 5;
			var other = new View(ref value);
			run(rows, ref other);
			CollectionAssert.AreEqual(new[] { 6, 7 }, rows.Values);
			Assert.AreEqual(5, value);
		}

		[TestMethod]
		public void SingleNameRetainsWholeRow()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Rows, int>>("whole.lua",
				"for row in rows do return row.Value end return 0", "rows");
			var rows = new Rows();
			Assert.AreEqual(2, run(rows));
			Assert.AreEqual(0, rows.Splits);
		}

		[TestMethod]
		[DataRow("point, n, view")]
		[DataRow("point : LuaDLR.Test.SnapshotIdentityTests.Point, n, view")]
		public void MixedOutputsRetainSnapshotRules(string names)
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Action<Rows>>("mixed.lua", $$"""
				for {{names}} in rows do
					view.Value = point.X + n
					point.X = 9
				end
				""", "rows");
			var rows = new Rows();
			StringAssert.Contains(Assert.ThrowsExactly<LuaRuntimeException>(() => run(rows)).Message, "immutable");
			CollectionAssert.AreEqual(new[] { 3, 4 }, rows.Values);
			Assert.AreEqual(1, rows.Closes);
		}

		[TestMethod]
		[DataRow("local function read() return view.Value end")]
		[DataRow("holder:Store(view)")]
		public void ViewCannotEscapeTheBody(string operation)
		{
			using var lua = new Lua();
			var error = Assert.ThrowsExactly<LuaParseException>(() => lua.CreateLambda<Action<Rows, TypedIterationTests.Holder>>(
				"escape.lua", $"for p, n, view in rows do\n{operation}\nend", "rows", "holder"));
			Assert.AreEqual(2, error.Line);
			StringAssert.Contains(error.Message, "view");
		}

		[TestMethod]
		[DataRow("a,b,c,d,e")]
		[DataRow("a,b,c,d,e,f,g")]
		public void RequiresExactAccessibleArity(string names)
		{
			using var lua = new Lua();
			var error = Assert.ThrowsExactly<LuaParseException>(() => lua.CreateLambda<Action<Rows>>(
				"arity.lua", $"for {names} in rows do end", "rows"));
			StringAssert.Contains(error.Message, "Deconstruct");
		}

		[TestMethod]
		[DataRow("view : object, n", "object")]
		[DataRow("view : LuaDLR.Test.TypedIterationTests.Holder, n", "Holder")]
		[DataRow("view, n : LuaDLR.Test.NativeViewTests.View", "View")]
		public void InvalidConversionDisposesTheEnumerator(string names, string target)
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Action<Rows>>("hint.lua", $"for {names} in rows do end", "rows");
			var rows = new Rows();
			StringAssert.Contains(Assert.ThrowsExactly<LuaRuntimeException>(() => run(rows)).Message, target);
			Assert.AreEqual(1, rows.Splits);
			Assert.AreEqual(1, rows.Closes);
		}

		[TestMethod]
		public void ModuleAccessSelectsInternalMethodOrRegisteredExtension()
		{
			LuaType.RegisterMethodExtension(typeof(Row), typeof(ScopedDeconstructionTests), "Deconstruct");
			using var lua = new Lua();
			var code = lua.CompileChunk("""
				local rows : LuaDLR.Test.ScopedDeconstructionTests.Rows = source
				for view, n, x, y in rows do return view.Value + n + x + y end
				""", "module.lua", null);
			var own = lua.CreateEnvironment(typeof(Row).Assembly);
			var guest = lua.CreateEnvironment();
			own["source"] = guest["source"] = new Rows();
			Assert.AreEqual(6, code.Run(guest)[0]);
			Assert.AreEqual(33, code.Run(own)[0]);
			Assert.AreEqual(6, code.Run(guest)[0]);
		}

		[TestMethod]
		public void OneChunkRequiresConsistentDeconstructionTypesAcrossModules()
		{
			LuaType.RegisterMethodExtension(typeof(Row), typeof(ScopedDeconstructionTests), "Deconstruct");
			using var lua = new Lua();
			var error = Assert.ThrowsExactly<LuaParseException>(() => lua.CompileChunk("""
				local rows : LuaDLR.Test.ScopedDeconstructionTests.Rows = source
				for a,b,c,d,e,f in rows do end
				""", "different.lua", null));
			Assert.AreEqual(2, error.Line);
			StringAssert.Contains(error.Message, "Row");
			StringAssert.Contains(error.Message, "View");
		}

		public static void Deconstruct(Row row, out int a, out int b, out int c, out int d, out int e, out int f)
			=> throw new InvalidOperationException();

		public static void Deconstruct(Row row, out View view, out int number, out int x, out int y)
		{
			row.Deconstruct(out view, out number);
			x = 1;
			y = 2;
		}
	}
}
