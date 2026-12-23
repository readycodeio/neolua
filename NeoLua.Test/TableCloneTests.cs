using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class TableCloneTests : TestHelper
	{
		[TestMethod]
		[DataRow("'hidden'")]
		[DataRow("false")]
		[DataRow("{}")]
		[DataRow("0")]
		public void RawMarkerHidesAndProtectsTheAttachedMetatable(string marker)
			=> TestCode($$"""
				local marker = {{marker}}
				local mt = {__metatable=marker}
				local t = setmetatable({}, mt)
				local key, value = next(mt)
				local ok, err = pcall(setmetatable, t, {})
				return getmetatable(mt), key, rawequal(value, marker),
				       rawget(t, '__metatable'), t.__metatable, ok, type(err),
				       rawequal(getmetatable(t), marker)
				""", null, "__metatable", true, null, null, false, "string", true);

		[TestMethod]
		public void ProtectionTracksMarkerChangesAndNeverLeaksTheActualMetatable()
			=> TestCode("""
				local mt = {__index={fallback=5}}
				local t = setmetatable({}, mt)
				rawset(mt, '__metatable', false)
				t.__metatable = {}
				local removed = pcall(setmetatable, t, nil)
				local ok, err = pcall(clone, t)
				local marker = getmetatable(t)
				mt.__metatable = nil
				local u = clone(t)
				return removed, ok, type(err), marker, u.fallback, rawequal(getmetatable(u), mt),
				       rawequal(rawget(u, '__metatable'), t.__metatable), select('#', getmetatable({}))
				""", false, false, "string", false, 5, true, true, 1);

		[TestMethod]
		public void RawCopyPreservesHolesKeyIdentityAndShallowAliases()
			=> TestCode("""
				local key, nested = {}, {}
				local t = { 1, 2, 3, [1000000]=4, [false]=5, [key]=nested, name=nested }
				t[2], t.self = nil, t
				local u = clone(t)
				u[1], u.name, u.added = 9, nil, 6
				u[key].value = 7
				return rawequal(t, u), t[1], u[1], u[2], u[3], u[1000000], u[false],
				       rawequal(u[key], t.name), t.name.value, rawequal(u.self, t), t.added
				""", false, 1, 9, null, 3, 4, 5, true, 7, true, null);

		[TestMethod]
		public void CloneBypassesMetamethodsAndKeepsTheSameMetatable()
			=> TestCode("""
				local function fail() error('metamethod called') end
				local mt = setmetatable({__pairs=fail, __index=fail, __newindex=fail, __changed=fail},
				                        {__index=fail})
				local t = setmetatable({1, name='raw'}, mt)
				local u = clone(t)
				mt.__index = {fallback=2}
				return u[1], rawget(u, 'name'), rawget(u, 'fallback'), u.fallback, rawequal(getmetatable(u), mt)
				""", 1, "raw", null, 2, true);

		[TestMethod]
		public void AliasedCloneReturnsOnePrimitiveIncludingNil()
			=> TestCode("""
				local copy = clone
				local clone = function(x) return 7 end
				return clone(1), copy(3), copy(1.5), copy('text'), copy(false), select('#',copy(nil)), copy(nil)
				""", 7, 3, 1.5, "text", false, 1, null);

		[TestMethod]
		[DataRow("")]
		[DataRow("function() end")]
		[DataRow("coroutine.create(function() end)")]
		[DataRow("setmetatable({}, {__metatable='secret'})")]
		[DataRow("setmetatable({}, {__metatable={}})")]
		public void UnsupportedInputsRaiseCatchableErrors(string input)
			=> TestCode($$"""
				local ok, err = pcall(function() return clone({{input}}) end)
				return type(clone), ok, type(err)
				""", "function", false, "string");

		public sealed class Host
		{
			public bool Called { get; private set; }
			public object Clone() { Called = true; return this; }
		}

		[TestMethod]
		public void RejectsHostObjectsArraysAndEnvironmentTables()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			env["host"] = host;
			env["array"] = new object[] { 1 };
			env["globals"] = env;
			TestResult(env.DoChunk("""
				local function rejected(x)
					local ok, err = pcall(clone, x)
					return not ok and type(err) == 'string'
				end
				return type(clone), rejected(host), rejected(array), rejected(globals)
				""", "clone.lua"), "function", true, true, true);
			Assert.IsFalse(host.Called);
		}
	}
}
