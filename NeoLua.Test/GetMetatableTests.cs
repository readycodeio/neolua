using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class GetMetatableTests : TestHelper
	{
		[TestMethod]
		public void DebugReturnsTheActualMetatableEvenWhenProtected()
			=> TestCode("""
				local mt = {__metatable='locked', __index={}}
				local t = setmetatable({}, mt)
				local actual = debug.getmetatable(t)
				return getmetatable(t), rawequal(actual, mt), type(actual.__index),
				       pcall(setmetatable, t, {}) == false
				""", "locked", true, "table", true);

		[TestMethod]
		public void DebugDistinguishesMissingArgumentsFromValuesWithoutMetatables()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new object();
			TestResult(env.DoChunk("""
				local get = debug.getmetatable
				return pcall(get) == false, select('#', get(nil)), get({}), get(1),
				       get(false), get(function() end), get(host)
				""", "debug.lua"), true, 1, null, null, null, null, null);
		}

		[TestMethod]
		public void ClearingTheGlobalKeepsTheOriginalLoadedDebugLibrary()
			=> TestCode("""
				local original = debug
				debug = nil
				return debug, rawequal(original, package.loaded.debug), rawequal(original, require('debug')),
				       pcall(getmetatable) == false, select('#', getmetatable(nil))
				""", null, true, true, true, 1);

		[TestMethod]
		public void StringsShareAMetatableWithinAnEnvironment()
		{
			using var lua = new Lua();
			var chunk = lua.CompileChunk("""
				local mt = debug.getmetatable('a')
				local previous = getmetatable('b')
				mt.__metatable = false
				return rawequal(previous, mt), rawequal(mt.__index, string),
				       getmetatable('c'), rawequal(debug.getmetatable('d'), mt)
				""", "string.lua", null);
			for (int i = 0; i < 2; i++)
				TestResult(lua.CreateEnvironment().DoChunk(chunk), true, true, false, true);
		}
	}
}
