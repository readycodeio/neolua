using System;
using System.Reflection;
using System.Reflection.Emit;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class ModuleConversionTests : TestHelper
	{
		public class Record
		{
			public int Number;
			internal int Field = 1;
			public int Mixed { get; internal set; } = 2;
			public int Private { get; private set; } = 3;
			public int Init { get; init; } = 4;
			protected internal int Shared { get; set; } = 5;
			public string Read() => $"{Number}/{Field}/{Mixed}/{Private}/{Init}/{Shared}";
		}

		public class Locked
		{
			public static int Count;
			private Locked() => Count++;
		}

		public class Owned
		{
			internal Owned() { }
		}

		public class Parsed
		{
			public string Value;
			public static Parsed Parse(string s) => new() { Value = "public " + s };
			internal static Parsed Parse(string s, IFormatProvider provider) => new() { Value = "internal " + s };
		}

		public class Receiver
		{
			public Receiver(Parsed value) => Field = value;
			public Parsed Field;
			public Parsed Property { get; set; }
			public static Parsed StaticField;
			public static Parsed StaticProperty { get; set; }
			public string Read(Parsed arg) => arg.Value;
			public static string ReadStatic(Parsed arg) => arg.Value;
		}

		internal class Hidden
		{
			public static Hidden Parse(string s) => new();
			public static implicit operator Hidden(int n) => new();
		}

		private static void Run(string code, Action<LuaResult, bool> check)
		{
			using var lua = new Lua();
			var chunk = lua.CompileChunk(code, "conversions.lua", null);
			var owner = typeof(Record).Assembly;
			var friend = new AssemblyName("ModuleFriend");
			friend.SetPublicKey(owner.GetName().GetPublicKey());
			var allowed = AssemblyBuilder.DefineDynamicAssembly(friend, AssemblyBuilderAccess.Run);
			foreach (var module in new[] { owner, typeof(string).Assembly, allowed, null, owner })
			{
				var env = module == null ? lua.CreateEnvironment() : lua.CreateEnvironment(module);
				env["text"] = "word";
				env["number"] = 42;
				env["arr"] = new Parsed[1];
				env["receiver"] = new Receiver(null);
				check(chunk.Run(env), module == owner || module == allowed);
			}
		}

		[TestMethod]
		public void TableConversionRequiresAVisibleParameterlessConstructor()
		{
			Locked.Count = 0;
			Run("""
				local private = pcall(function() return cast(LuaDLR.Test.ModuleConversionTests.Locked, {}) end)
				local internal = pcall(function()
					local x : LuaDLR.Test.ModuleConversionTests.Owned = {}
					return x
				end)
				return private, internal
				""", (r, allowed) => TestResult(r, false, allowed));
			Assert.AreEqual(0, Locked.Count);
		}

		[TestMethod]
		public void TableConversionChecksFieldsAndSetters()
			=> Run("""
				local source = { Number = 10, Field = 11, Mixed = 12, Private = 13, Init = 14, Shared = 15 }
				local function read()
					local r : LuaDLR.Test.ModuleConversionTests.Record = source
					return r:Read()
				end
				local first = read()
				source.Number = 20
				return first, read(), cast(LuaDLR.Test.ModuleConversionTests.Record, source):Read()
				""", (r, allowed) =>
				{
					var suffix = allowed ? "/11/12/3/4/15" : "/1/2/3/4/5";
					TestResult(r, "10" + suffix, "20" + suffix, "20" + suffix);
				});

		[TestMethod]
		[DataRow(false, "'word'")]
		[DataRow(false, "text")]
		[DataRow(true, "'word'")]
		[DataRow(true, "text")]
		public void AssignmentsUseTheSameConversionAsLocals(bool typed, string source)
			=> Run($$"""
				local R <const> = clr.LuaDLR.Test.ModuleConversionTests.Receiver
				local x : LuaDLR.Test.ModuleConversionTests.Parsed = {{source}}
				local a {{(typed ? ": LuaDLR.Test.ModuleConversionTests.Parsed[]" : "")}} = arr
				local r {{(typed ? ": R" : "")}} = receiver
				a[0] = {{source}}
				r.Field = {{source}}
				r.Property = {{source}}
				R.StaticField = {{source}}
				R.StaticProperty = {{source}}
				return x.Value, a[0].Value, r.Field.Value, r.Property.Value, R.StaticField.Value, R.StaticProperty.Value
				""", (r, allowed) =>
				{
					var expected = allowed ? "internal word" : "public word";
					TestResult(r, expected, expected, expected, expected, expected, expected);
				});

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void ArgumentsUseTheCallingModule(bool typed)
			=> Run($$"""
				local R {{(typed ? "<const>" : "")}} = clr.LuaDLR.Test.ModuleConversionTests.Receiver
				local r {{(typed ? ": R" : "")}} = receiver
				local f = r.Read
				return r:Read('word'), f(text), R.ReadStatic('word'), R('word').Field.Value
				""", (r, allowed) =>
				{
					var expected = allowed ? "internal word" : "public word";
					TestResult(r, expected, expected, expected, expected);
				});

		[TestMethod]
		public void ParseOverloadsRespectTheModule()
			=> Run("""
				local x : LuaDLR.Test.ModuleConversionTests.Parsed = 'word'
				local function read() : LuaDLR.Test.ModuleConversionTests.Parsed return text end
				local function values() return text, "ignored" end
				return x.Value, cast(LuaDLR.Test.ModuleConversionTests.Parsed, text).Value, read().Value,
					cast(LuaDLR.Test.ModuleConversionTests.Parsed, values()).Value
				""", (r, allowed) =>
				{
					var expected = allowed ? "internal word" : "public word";
					TestResult(r, expected, expected, expected, expected);
				});

		[TestMethod]
		[DataRow("'word'")]
		[DataRow("text")]
		[DataRow("42")]
		[DataRow("number")]
		public void HiddenParseAndImplicitOperators(string source)
			=> Run($$"""
				local ok = pcall(function() return cast(LuaDLR.Test.ModuleConversionTests.Hidden, {{source}}) end)
				return ok
				""", (r, allowed) => TestResult(r, allowed));
	}
}
