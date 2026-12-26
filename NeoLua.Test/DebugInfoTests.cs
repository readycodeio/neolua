using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LuaDLR.Test
{
	[TestClass]
	public class DebugInfoTests : TestHelper
	{
		[TestMethod]
		public void CallerAndDefinitionHaveDifferentLines()
			=> TestCode("""
				local function probe()
				    local here = debug.getinfo(1, "Sl")
				    local caller = debug.getinfo(2)
				    return here.what, here.currentline, here.linedefined, here.lastlinedefined,
				        caller.what, caller.currentline, caller.short_src, caller.source
				end
				local a,b,c,d,e,f,g,h = probe()
				return a,b,c,d,e,f,g,h
				""", "Lua", 2, 1, 6, "main", 7, "test.lua", "@test.lua");

		[TestMethod]
		public void SuccessiveCallsUpdateTheCallerLine()
			=> TestCode("""
				local function read()
				    local caller = debug.getinfo(2, "Sl")
				    return caller.currentline, caller.short_src
				end
				local function run()
				    local a = read()
				    local b, file = read()
				    return a,b,file
				end
				return run()
				""", 6, 7, "test.lua");

		[TestMethod]
		public void FunctionQueriesReportSignatureWithoutInvoking()
			=> TestCode("""
				local function sample(x, ...)
				    return x
				end
				local t = debug.getinfo(sample, "Sulf")
				return t.what, t.linedefined, t.lastlinedefined, t.nparams, t.isvararg, t.currentline, t.func == sample
				""", "Lua", 1, 3, 1, true, -1, true);

		[TestMethod]
		public void FailedCallsRestoreTheStackAndOptionsFilterFields()
			=> TestCode("""
				local ok = pcall(function() error("boom") end)
				local line = debug.getinfo(1,"l")
				return ok, line.source == nil, line.currentline, debug.getinfo(999) == nil,
				    debug.getinfo(0, "S").what, pcall(debug.getinfo, 1, "?") == false
				""", false, true, 2, true, "C", true);

		[TestMethod]
		public void RecursiveCallsHaveSeparateFrames()
			=> TestCode("""
				local function recurse(n)
				    if n > 0 then
				        local res = recurse(n-1)
				        return res
				    end
				    return debug.getinfo(3,"l").currentline
				end
				return recurse(3)
				""", 3);

		[TestMethod]
		public void LoadKeepsTheSuppliedSourceName()
			=> TestCode("""
				local f = assert(load("local t = debug.getinfo(1, 'Sl') return t.source,t.short_src,t.currentline", "@folder/tool.lua"))
				return f()
				""", "@folder/tool.lua", "folder/tool.lua", 1);

		[TestMethod]
		public void MultilineCallsHaveIndependentLocations()
			=> TestCode("""
				local function here() return debug.getinfo(2,"l").currentline end
				local a,b = here(),
				    here()
				return a,b
				""", 2, 3);

		[TestMethod]
		public void LoopConditionRestoresItsOwnLine()
			=> TestCode("""
				local calls, lines = 0, {}
				local function repeatCheck()
				    calls = calls + 1
				    lines[calls] = debug.getinfo(2, 'l').currentline
				    return calls <= 1
				end
				while repeatCheck() do
				    tostring(1)
				end
				return lines[1],lines[2]
				""", 7, 7);

		[TestMethod]
		public void NestedArgumentsReportTheirCallingLine()
			=> TestCode("""
				local function outer(x) return debug.getinfo(2,'l').currentline,x end
				local function inner() return debug.getinfo(2,'l').currentline end
				local a,b = outer(
				    inner())
				return a,b
				""", 3, 4);

		[TestMethod]
		public void IndexMetamethodCanInspectItsCaller()
			=> TestCode("""
				local t = setmetatable({}, {__index = function()
				    local caller = debug.getinfo(2, 'Sl')
				    return caller.what .. ':' .. caller.currentline
				end})
				local function read() return t.value end
				local v = read()
				return v
				""", "Lua:5");

		[TestMethod]
		public void LoadedFunctionsKeepSeparateSourceNames()
			=> TestCode("""
				local a = assert(load('return 42', '@folder/a.lua'))
				local b = assert(load('return 1', '@folder/b.lua'))
				local info = debug.getinfo(a, 'Sf')
				return info.what, info.source, info.short_src, info.func == a, debug.getinfo(b,'S').source
				""", "main", "@folder/a.lua", "folder/a.lua", true, "@folder/b.lua");
	}
}
