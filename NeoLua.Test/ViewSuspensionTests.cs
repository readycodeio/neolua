using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class ViewSuspensionTests : TestHelper
	{
		public readonly ref struct View
		{
			public int Read() => 23;
			public int ReadAfter(int value) => Read() + value;
		}

		public View Open() => new View();
		public View OpenAfter(int value) => new View();
		public int Pause()
		{
			LuaThread.yield(new object[] { "pause" });
			return 1;
		}

		public int ReadAfter(View view, int value) => view.ReadAfter(value);

		public int InvokeOptional(Func<LuaResult> callback, ReadOnlySpan<char> text = default)
			=> Invoke(text, callback);

		public int Invoke(ReadOnlySpan<char> text, Func<LuaResult> callback)
		{
			callback();
			return text.Length;
		}

		[TestMethod]
		[DataRow("local host = source")]
		[DataRow("local host : LuaDLR.Test.ViewSuspensionTests = source")]
		public void ImplicitSpanPreventsYieldUntilTheCallUnwinds(string declaration)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["source"] = this;
			var result = env.DoChunk($$"""
				{{declaration}}
				local co = coroutine.create(function()
					local function pause() coroutine.yield("unsafe") end
					local ok, message = pcall(function() host:Invoke("abc", pause) end)
					local length = host:Invoke("abc", function() end)
					local optional, err = pcall(function() host:InvokeOptional(pause) end)
					coroutine.yield("after", ok, message, optional, err)
					return length
				end)
				local ok, stage, success, message, optional, err = coroutine.resume(co)
				return ok, stage, success, message, optional, err, coroutine.resume(co)
				""", "span.lua");
			TestResult(result, true, "after", false, "cannot yield while a view is in scope",
				false, "cannot yield while a view is in scope", true, 3);
		}

		private delegate int ReadView(View view, object pause);

		[TestMethod]
		public void IndirectYieldFromAViewParameterFailsAndUnwindsBeforeTheCallerYields()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var read = lua.CreateLambda<ReadView>("read", "pause() return view:Read()");
			env["visit"] = new Func<object, int>(pause => read(Open(), pause));
			var result = env.DoChunk("""
				local co = coroutine.create(function()
					local ok, message = pcall(visit, function() coroutine.yield("unsafe") end)
					coroutine.yield("after", ok, message)
					return visit(function() end)
				end)
				local ok, stage, success, message = coroutine.resume(co)
				return ok, stage, success, message, coroutine.resume(co)
				""", "parameter.lua");
			TestResult(result, true, "after", false, "cannot yield while a view is in scope", true, 23);
		}

		[TestMethod]
		[DataRow("coroutine.yield('unsafe')")]
		[DataRow("pause()")]
		public void ALocalBlocksYieldUntilItsBlockEnds(string attempt)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["source"] = this;
			var result = env.DoChunk($"""
				local host : LuaDLR.Test.ViewSuspensionTests = source
				local function pause() coroutine.yield('unsafe') end
				local co = coroutine.create(function()
					local value, ok, message
					do
						coroutine.yield("before")
						local v : LuaDLR.Test.ViewSuspensionTests.View = host:Open()
						do local copy : LuaDLR.Test.ViewSuspensionTests.View = v end
						ok, message = pcall(function() {attempt} end)
						value = v:Read()
					end
					coroutine.yield("after", ok, message)
					return value
				end)
				local ok1, before = coroutine.resume(co)
				local ok2, after, success, message = coroutine.resume(co)
				return ok1, before, ok2, after, success, message, coroutine.resume(co)
				""", "local.lua");
			TestResult(result, true, "before", true, "after", false, "cannot yield while a view is in scope", true, 23);
		}

		[TestMethod]
		[DataRow("local v = host:Open() coroutine.yield('unsafe') return v:Read()")]
		[DataRow("local v <const> = host:Open(), host:Pause() return v:Read()")]
		[DataRow("local v, n = host:Open(), host:Pause() return v:Read()")]
		[DataRow("local v : LuaDLR.Test.ViewSuspensionTests.View = host:Open() coroutine.yield('unsafe') return v:Read()")]
		[DataRow("local v : LuaDLR.Test.ViewSuspensionTests.View = host:Open(), host:Pause() return v:Read()")]
		[DataRow("local n, v : LuaDLR.Test.ViewSuspensionTests.View = 1, host:Open(), host:Pause() return v:Read()")]
		[DataRow("local v : LuaDLR.Test.ViewSuspensionTests.View = host:Open(host:Pause()); return v:Read()")]
		[DataRow("local v : LuaDLR.Test.ViewSuspensionTests.View = host:OpenAfter(1, host:Pause()); return v:Read()")]
		[DataRow("return host:Open():ReadAfter(host:Pause())")]
		[DataRow("return host:ReadAfter(host:Open(), host:Pause())")]
		[DataRow("local M <const> = clr.System.MemoryExtensions return M.AsSpan('abc'):Slice(1) == M.AsSpan('abc', host:Pause())")]
		public void ADirectYieldWithALiveViewFailsWithoutSuspending(string operation)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["source"] = this;
			var result = env.DoChunk($"""
				local host : LuaDLR.Test.ViewSuspensionTests = source
				local co = coroutine.create(function() {operation} end)
				local ok, message = coroutine.resume(co)
				return ok, message, coroutine.status(co)
				""", "call.lua");
			TestResult(result, false, "cannot yield while a view is in scope", "dead");
		}

		[TestMethod]
		[DataRow("return host:OpenAfter(host:Pause()):Read()")]
		[DataRow("return host:ReadAfter(host:OpenAfter(host:Pause()), 0)")]
		public void YieldIsAllowedBeforeATemporaryViewIsCreated(string operation)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["source"] = this;
			var result = env.DoChunk($"""
				local host : LuaDLR.Test.ViewSuspensionTests = source
				local co = coroutine.create(function() {operation} end)
				local ok, stage = coroutine.resume(co)
				return ok, stage, coroutine.resume(co)
				""", "temporary.lua");
			TestResult(result, true, "pause", true, 23);
		}

		[TestMethod]
		public void InitializersAndChildCoroutinesCanYieldWithoutALiveViewOnTheirStack()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["source"] = this;
			var result = env.DoChunk("""
				local host : LuaDLR.Test.ViewSuspensionTests = source
				local co = coroutine.create(function()
					local v : LuaDLR.Test.ViewSuspensionTests.View = host:OpenAfter(host:Pause())
					local child = coroutine.create(function() coroutine.yield("child") return "done" end)
					local ok, value = coroutine.resume(child)
					return v:Read(), ok, value, coroutine.resume(child)
				end)
				local ok, stage = coroutine.resume(co)
				return ok, stage, coroutine.resume(co)
				""", "child.lua");
			TestResult(result, true, "pause", true, 23, true, "child", true, "done");
		}

		[TestMethod]
		public void OnlyClosersInsideTheViewLifetimeAreBlockedFromYielding()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["source"] = this;
			var result = env.DoChunk("""
				local host : LuaDLR.Test.ViewSuspensionTests = source
				local V <const> = clr.LuaDLR.Test.ViewSuspensionTests.View
				local blocked, reason
				local co = coroutine.create(function()
					local outer <close> = setmetatable({}, { __close = function()
						coroutine.yield("released", blocked, reason)
					end })
					local view : V <const> = host:Open()
					local inner <close> = setmetatable({}, { __close = function()
						blocked, reason = pcall(coroutine.yield, "unsafe")
					end })
					return view:Read()
				end)
				local ok, stage, success, message = coroutine.resume(co)
				return ok, stage, success, message, coroutine.resume(co)
				""", "cleanup.lua");
			TestResult(result, true, "released", false, "cannot yield while a view is in scope", true, 23);
		}

		[TestMethod]
		public void ClosingDuringAViewInitializerUnwindsEarlierResources()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["source"] = this;
			var result = env.DoChunk("""
				local host : LuaDLR.Test.ViewSuspensionTests = source
				local V <const> = clr.LuaDLR.Test.ViewSuspensionTests.View
				local calls = 0
				local co = coroutine.create(function()
					local resource <close> = setmetatable({}, { __close = function() calls = calls + 1 end })
					local view : V <const> = host:OpenAfter(host:Pause())
					return view:Read()
				end)
				local ok, stage = coroutine.resume(co)
				local closed = coroutine.close(co)
				return ok, stage, closed, calls, coroutine.status(co)
				""", "closing.lua");
			TestResult(result, true, "pause", true, 1, "dead");
		}

		[TestMethod]
		public void BackwardJumpsAndBreakEndOnlyTheCurrentViewScope()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["source"] = this;
			var result = env.DoChunk("""
				local host : LuaDLR.Test.ViewSuspensionTests = source
				local co = coroutine.create(function()
					local count = 0
					while true do
						::again::
						coroutine.yield(count)
						local v : LuaDLR.Test.ViewSuspensionTests.View = host:Open()
						local ok = pcall(coroutine.yield, "unsafe")
						if ok then return "unexpected" end
						count = count + v:Read()
						if count < 40 then goto again end
						break
					end
					coroutine.yield(count)
					return "done"
				end)
				local ok1, a = coroutine.resume(co)
				local ok2, b = coroutine.resume(co)
				local ok3, c = coroutine.resume(co)
				return ok1, a, ok2, b, ok3, c, coroutine.resume(co)
				""", "loop.lua");
			TestResult(result, true, 0, true, 23, true, 46, true, "done");
		}
	}
}
