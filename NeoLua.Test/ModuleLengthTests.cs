using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class ModuleLengthTests : TestHelper
	{
		internal sealed class Hidden
		{
			public int Count => 11;
		}

		public sealed class Counter
		{
			internal int Count => 12;
		}

		public sealed class Mixed
		{
			public int Count { internal get; set; } = 13;
			public int Length => 14;
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void HiddenTypeDoesNotExposeCountThroughLength(bool ownerFirst)
		{
			using var lua = new Lua();
			var chunk = lua.CompileChunk("""
				local ok, n = pcall(function() return #x end)
				return x.Count, ok, ok and n
				""", "hidden.lua", null);
			var own = lua.CreateEnvironment(typeof(Hidden).Assembly);
			var other = lua.CreateEnvironment();
			own["x"] = other["x"] = new Hidden();
			foreach (var env in ownerFirst ? new[] { own, other, own } : new[] { other, own, other })
			{
				if (env == own)
					TestResult(chunk.Run(env), 11, true, 11);
				else
					TestResult(chunk.Run(env), null, false, false);
			}
		}

		[TestMethod]
		[DataRow("")]
		[DataRow(": LuaDLR.Test.ModuleLengthTests.Counter")]
		public void InternalCountUsesDefiningModule(string declaration)
		{
			using var lua = new Lua();
			var chunk = lua.CompileChunk($$"""
				local x {{declaration}} = value
				return function() return #x end
				""", "counter.lua", null);
			var own = lua.CreateEnvironment(typeof(Counter).Assembly);
			var other = lua.CreateEnvironment(typeof(string).Assembly);
			own["value"] = other["value"] = new Counter();
			other["read"] = chunk.Run(own)[0];
			own["read"] = chunk.Run(other)[0];
			TestResult(other.DoChunk("return read()", "other.lua"), 12);
			TestResult(own.DoChunk("local ok = pcall(read) return ok", "own.lua"), false);
		}

		[TestMethod]
		public void CountPrecedesLengthOnlyForVisibleGetters()
		{
			using var lua = new Lua();
			var chunk = lua.CompileChunk("return #x", "mixed.lua", null);
			var own = lua.CreateEnvironment(typeof(Mixed).Assembly);
			var other = lua.CreateEnvironment();
			own["x"] = other["x"] = new Mixed();
			TestResult(chunk.Run(own), 13);
			TestResult(chunk.Run(other), 14);
			Assert.AreEqual(14, Lua.RtLength(new Mixed()));
			Assert.ThrowsExactly<LuaRuntimeException>(() => Lua.RtLength(new Hidden()));
		}

		[TestMethod]
		public void StandardLengthPathsStillWork()
		{
			using var lua = new Lua();
			using var stream = new MemoryStream(new byte[5]);
			var env = lua.CreateEnvironment(typeof(Counter).Assembly);
			env["stream"] = stream;
			env["items"] = new[] { 1, 2 };
			TestResult(env.DoChunk("return #'abc', #{4}, #stream, #items", "length.lua"), 3, 1, 5, 2);
		}
	}
}
