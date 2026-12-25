using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class LocalInferenceTests
	{
		public struct Point(int x)
		{
			public int X = x;
			public readonly int Value => X;
			public int Next => ++X;
		}

		public sealed class Host
		{
			public int Number => 7;
			public Point Position => new(5);
			public Point Other => new(8);
			public void Increment(ref int value) => value++;
		}

		[TestMethod]
		[DataRow("local x = host.Number return x", 7)]
		[DataRow("local p = host.Position return p.Value", 5)]
		[DataRow("local p = host.Position local x = p.X x = p.Value return x", 5)]
		[DataRow("local p = host.Position if change then p = host.Other end local x = p.X return x", 8)]
		public void ExactReadsAndWritesAvoidBoxing(string script, int expected)
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Host, bool, int>>("read.lua", script, "host", "change");
			var host = new Host();
			for (var i = 0; i < 2048; i++)
				run(host, (i & 1) == 0);

			var start = GC.GetAllocatedBytesForCurrentThread();
			var sum = 0;
			for (var i = 0; i < 1024; i++)
				sum += run(host, true);
			var bytes = GC.GetAllocatedBytesForCurrentThread() - start;

			Assert.AreEqual(expected * 1024, sum);
			Assert.AreEqual(0L, bytes);
		}

		[TestMethod]
		[DataRow("local p = host.Position local x = p.X sum = sum + x")]
		[DataRow("local p = host.Position sum = sum + p.Value")]
		public void NumericAggregationKeepsTheTypedAccumulator(string body)
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Host, long>>("sum.lua",
				$"local sum : long = 0 for i = 1, 100 do {body} end return sum", "host");
			var host = new Host();
			for (var i = 0; i < 128; i++)
				run(host);
			var start = GC.GetAllocatedBytesForCurrentThread();
			var total = run(host);
			var bytes = GC.GetAllocatedBytesForCurrentThread() - start;
			Assert.AreEqual(500L, total);
			Assert.AreEqual(0L, bytes);
		}

		[TestMethod]
		public void MixedWritesCanChangeTypeAndKeepEarlierReads()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Host, bool, LuaResult>>("mixed.lua", """
				local p = host.Position
				local x = p.Value
				if change then p = 'other' x = false end
				return x, p, nil
				""", "host", "change");
			CollectionAssert.AreEqual(new object[] { 5, new Point(5), null }, run(new Host(), false).Values);
			CollectionAssert.AreEqual(new object[] { false, "other", null }, run(new Host(), true).Values);
		}

		[TestMethod]
		public void GettersWithSideEffectsReadADefensiveCopy()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Host, LuaResult>>("getter.lua",
				"local p = host.Position return p.Next, p.Next, p.X", "host");
			CollectionAssert.AreEqual(new object[] { 6, 6, 5 }, run(new Host()).Values);
		}

		[TestMethod]
		public void SnapshotsRetainIdentityAndGettersCannotMutateTheirStorage()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Host, LuaResult>>("alias.lua", """
				local p = host.Position
				local alias = p
				return p.Next, alias.Next, p.X, p, alias
				""", "host");
			var result = run(new Host());
			Assert.AreEqual(5, result.Count);
			CollectionAssert.AreEqual(new object[] { 6, 6, 5, new Point(5), new Point(5) }, result.Values);
			Assert.AreSame(result[3], result[4]);
			Assert.IsTrue(LuaStruct.IsSnapshot(result[3]));
		}

		[TestMethod]
		public void ClosureReadsTheCurrentBindingAfterRefWrite()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Host, int>>("capture.lua", """
				local x = host.Number
				local function read() return x end
				host:Increment(ref x)
				return read()
				""", "host");
			Assert.AreEqual(8, run(new Host()));
		}
	}
}
