using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class BuiltinTypeTests : TestHelper
	{
		[TestMethod]
		[DataRow("bool", typeof(bool))]
		[DataRow("byte", typeof(byte))]
		[DataRow("sbyte", typeof(sbyte))]
		[DataRow("char", typeof(char))]
		[DataRow("decimal", typeof(decimal))]
		[DataRow("double", typeof(double))]
		[DataRow("float", typeof(float))]
		[DataRow("int", typeof(int))]
		[DataRow("uint", typeof(uint))]
		[DataRow("nint", typeof(nint))]
		[DataRow("nuint", typeof(nuint))]
		[DataRow("long", typeof(long))]
		[DataRow("ulong", typeof(ulong))]
		[DataRow("short", typeof(short))]
		[DataRow("ushort", typeof(ushort))]
		[DataRow("object", typeof(object))]
		[DataRow("string", typeof(string))]
		[DataRow("delegate", typeof(Delegate))]
		[DataRow("dynamic", typeof(object))]
		[DataRow("void", typeof(void))]
		public void RootNamesAreCanonicalTypeValues(string name, Type expected)
		{
			using var lua = new Lua();
			var result = lua.CreateEnvironment().DoChunk($$"""
				local C = clr
				return clr.{{name}}, C.{{name}}, clr.{{expected.FullName}}, C["{{name}}"]
				""", "builtin.lua");
			Assert.AreEqual(4, result.Count);
			Assert.AreSame(LuaType.GetType(expected), LuaType.GetType(name));
			foreach (var item in result.Values)
				Assert.AreSame(LuaType.GetType(expected), item);
		}

		[TestMethod]
		public void RuntimeNamesCanVaryAtOneIndexSite()
			=> TestCode("""
				local C = clr
				local function lookup(key) return C[key] end
				return lookup('string'), lookup('int'), lookup('missing'), lookup('string')
				""", LuaType.GetType(typeof(string)), LuaType.GetType(typeof(int)), null, LuaType.GetType(typeof(string)));

		[TestMethod]
		public void SharedIndexSitesStillReadArraysAndTables()
			=> TestCode("""
				local function lookup(target, key) return target[key] end
				local t = { int = 'entry' }
				local vector = lookup(clr.int, 3)
				return lookup(clr, 'int'), lookup(t, 'int'), lookup(vector, 1),
					lookup(clr, 'Int'), lookup(clr, 'dynamic')
				""", LuaType.GetType(typeof(int)), "entry", 0, null, LuaType.GetType(typeof(object)));

		[TestMethod]
		public void AliasesAreTableKeysAndLeaveOrdinaryNamesAlone()
			=> TestCode("""
				local C = clr
				local keys = { [C.string] = 'text', [clr.dynamic] = 'any', string = 'member' }
				local stringLib = string
				local string = 'local'
				return keys[clr.System.String], keys[clr.object], keys.string, stringLib.upper('abc'), string
				""", "text", "any", "member", "ABC", "local");

		[TestMethod]
		[DataRow("local map = clr.System.Collections.Generic.Dictionary[clr.System.Type, clr.string]()")]
		[DataRow("local M <const> = clr.System.Collections.Generic.Dictionary[clr.System.Type, clr.string]; local map : M = M()")]
		public void TypeKeyedDictionariesUseTheirPublicIndexer(string declaration)
		{
			using var lua = new Lua();
			var result = lua.CreateEnvironment().DoChunk($$"""
				{{declaration}}
				map[clr.int] = 'number'
				map[clr.System.String] = 'text'
				return map, map[clr.System.Int32], map[clr.string]
				""", "types.lua");
			Assert.AreEqual(3, result.Count);
			Assert.AreEqual("number", result[1]);
			Assert.AreEqual("text", result[2]);
			var map = (Dictionary<Type, string>)result[0];
			Assert.AreEqual("number", map[typeof(int)]);
			Assert.AreEqual("text", map[typeof(string)]);
		}

		[TestMethod]
		public void OnlyTypeKeyedDictionariesUnwrapTheType()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var types = new Dictionary<Type, string>();
			var wrappers = new Dictionary<LuaType, string>();
			var objects = new Dictionary<object, string>();
			env["types"] = types;
			env["wrappers"] = wrappers;
			env["objects"] = objects;
			var result = env.DoChunk("""
				local function roundTrip(map, label)
					map[clr.string] = label
					return map[clr.System.String]
				end
				return roundTrip(objects, 'object'), roundTrip(types, 'type'), roundTrip(wrappers, 'wrapper')
				""", "keys.lua");
			TestResult(result, "object", "type", "wrapper");
			Assert.AreSame(typeof(string), types.Keys.Single());
			Assert.AreSame(LuaType.GetType(typeof(string)), objects.Keys.Single());
			Assert.AreSame(LuaType.GetType(typeof(string)), wrappers.Keys.Single());
		}

		private interface IPrivateIndexer
		{
			string this[object key] { get; set; }
		}

		private sealed class HiddenIndexer : IPrivateIndexer
		{
			public bool Called { get; private set; }
			string IPrivateIndexer.this[object key]
			{
				get { Called = true; return "private"; }
				set => Called = true;
			}
		}

		[TestMethod]
		public void AnExplicitImplementationAloneDoesNotExposeAnIndexer()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var hidden = new HiddenIndexer();
			env["hidden"] = hidden;
			TestResult(env.DoChunk("""
				local write = pcall(function() hidden[clr.int] = 'x' end)
				local read = pcall(function() return hidden[clr.int] end)
				return write, read
				""", "hidden.lua"), false, false);
			Assert.IsFalse(hidden.Called);
		}

		[TestMethod]
		public void RuntimeArgumentsBuildNestedCollectionsAndArrays()
		{
			using var lua = new Lua();
			var result = lua.CreateEnvironment().DoChunk("""
				local C = clr
				local G = C.System.Collections.Generic
				local items = G.Dictionary[C.string, G.List[C.int[]]]()
				local values = G.List[C.int[]]()
				local pair = C.int[2]
				pair[0], pair[1] = 4, 8
				values:Add(pair)
				items:Add("numbers", values)
				return items, items["numbers"][0][1]
				""", "nested.lua");
			Assert.AreEqual(2, result.Count);
			Assert.IsInstanceOfType<Dictionary<string, List<int[]>>>(result[0]);
			Assert.AreEqual(8, result[1]);
		}

		[TestMethod]
		public void RuntimeGenericArgumentsMatchTheDeclaredListType()
			=> TestCode("""
				local C = clr
				local values = C.int[2, 3]
				local items : System.Collections.Generic.List[clr.string] = C.System.Collections.Generic.List[C["string"]]()
				items:Add("hello")
				values[0, 0] = #items[0]
				return values[0, 0]
				""", 5);

		[TestMethod]
		public void AnnotationsAndLocalTypeAliasesUseTheSameTypes()
			=> TestCode("""
				local List <const> = clr.System.Collections.Generic.List[clr.string]
				local items : System.Collections.Generic.List[clr.string] = List()
				local function add(s : clr.string) : clr.void items:Add(s) end
				add('a')
				local Vec <const> = clr.int[]
				local v : Vec = clr.int[2]
				v[1] = 5
				return items[0], cast(clr.int, v[1])
				""", "a", 5);

		public sealed class Picker
		{
			public string Pick(string text, int n) => text + n;
			public string Pick(int n, string text) => n + text;
		}

		[TestMethod]
		public void TypeValuesSelectOverloads()
			=> TestCode("""
				local picker = clr.LuaDLR.Test.BuiltinTypeTests.Picker()
				local pick = picker.Pick
				local Number <const> = clr.int
				return pick(picker, 'v' : clr.string, 1 : Number), pick(picker, 2 : Number, 'v' : clr.string)
				""", "v1", "2v");

		[TestMethod]
		[DataRow("clr.int")]
		[DataRow("clr.System.Int32")]
		public void ArrayConstructorsAndRectangularArraysMatchFullNames(string name)
		{
			using var lua = new Lua();
			var result = lua.CreateEnvironment().DoChunk($$"""
				local vector : {{name}}[] = {{name}}[](3, 7)
				local grid = {{name}}[2, 3]
				grid[1, 2] = vector[1]
				return vector, grid, grid[1, 2]
				""", "array.lua");
			Assert.AreEqual(3, result.Count);
			CollectionAssert.AreEqual(new[] { 3, 7 }, (int[])result[0]);
			var grid = (int[,])result[1];
			Assert.AreEqual(2, grid.GetLength(0));
			Assert.AreEqual(3, grid.GetLength(1));
			Assert.AreEqual(7, result[2]);
		}

		[TestMethod]
		[DataRow("clr['string']")]
		[DataRow("C.string")]
		[DataRow("C['string']")]
		public void ConstantRootAndLiteralKeySupportLocalTypeAliases(string lookup)
			=> TestCode($$"""
				local C <const> = clr
				local T <const> = {{lookup}}
				local text : T = 'ok'
				return text, T
				""", "ok", LuaType.GetType(typeof(string)));

		[TestMethod]
		public void CustomAnnotationsAndExistingNamesStillResolve()
		{
			LuaType.RegisterTypeAlias("BuiltinTestPicker", typeof(Picker));
			TestCode("""
				local picker : BuiltinTestPicker = clr.LuaDLR.Test.BuiltinTypeTests.Picker()
				local t : table = {}
				t.text = picker:Pick('p', 2)
				return t.text, clr.System.Int32
				""", "p2", LuaType.GetType(typeof(int)));
			Assert.AreEqual("object", LuaType.GetType(typeof(object)).AliasName);
		}

		[TestMethod]
		public void SandboxedAliasesStayRuntimeValues()
		{
			using var lua = new Lua();
			var options = new LuaCompileOptions
			{
				DynamicSandbox = value => value is LuaType t && t.Type == typeof(string) ? "filtered" : value
			};
			var chunk = lua.CompileChunk("""
				local C <const> = clr
				local a <const> = clr.string
				local b <const> = C['string']
				return a, b
				""", "sandbox.lua", options);
			TestResult(lua.CreateEnvironment().DoChunk(chunk), "filtered", "filtered");
		}

		[TestMethod]
		[DataRow("clr.void")]
		[DataRow("clr.System.Void")]
		public void InvalidArrayAnnotationsAreScriptErrors(string element)
		{
			using var lua = new Lua();
			Assert.ThrowsExactly<LuaParseException>(() => lua.CompileChunk($"local values : {element}[]", "array.lua", null));
		}

		[TestMethod]
		public void DisabledClrLeavesScriptTablesUntouched()
		{
			using var lua = new Lua();
			var chunk = lua.CompileChunk("""
				local clr = { string = 7, int = 4 }
				return clr.string, clr["int"]
				""", "disabled.lua", new LuaCompileOptions { ClrEnabled = false });
			TestResult(lua.CreateEnvironment().DoChunk(chunk), 7, 4);
		}
	}
}
