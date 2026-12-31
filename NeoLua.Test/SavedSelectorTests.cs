using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class SavedSelectorTests
	{
		internal sealed class Hidden { }

		public sealed class Host
		{
			public int Calls;
			public Host Get() { Calls++; return this; }
			public string Echo() => "empty";
			public string Echo(int n) => "number";
			public string Read<T>(int n) => typeof(T).Name + ":int";
			public string Read<T>(long n) => typeof(T).Name + ":long";
			public int Add(int n, int amount) => n + amount;
			public void Add(ref int n, int amount) => n += amount;
			internal int Secret() => 23;
			public T Identity<T>(T value) => value;
		}

		[TestMethod]
		public void CachedSelectorsUseTheReceiverSuppliedAtInvocation()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var builder = new System.Text.StringBuilder();
			var other = new System.Text.StringBuilder();
			env["sb"] = builder;
			env["other"] = other;
			env.DoChunk("""
				local function selectAppend(target) return target.Append : function(clr.string) end
				local append = selectAppend(sb)
				local appendOther = selectAppend(other)
				append(sb, 'a')
				append(other, 'b')
				appendOther(sb, 'c')
				""", "save.lua");
			Assert.AreEqual("ac", builder.ToString());
			Assert.AreEqual("b", other.ToString());
		}

		[TestMethod]
		public void SelectionCanBeInvokedImmediatelyAndChained()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			env["host"] = host;
			var result = env.DoChunk("""
				local T <const> = clr.int
				local abs = clr.System.Math.Abs : function(T)
				local function invoke(f) return f(host) end
				return host:Get().Echo : function()(host):ToUpper(), abs(-3 : T),
					invoke(host.Echo : function()), host.Get : function()(host).Echo : function(int)(host, 2)
				""", "chain.lua");
			CollectionAssert.AreEqual(new object[] { "EMPTY", 3, "empty", "number" }, result.Values);
			Assert.AreEqual(2, host.Calls);
		}

		[TestMethod]
		public void ClosedGenericSelectionResolvesOnlyItsExactParameterList()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk("""
				local f = host.Read[clr.int] : function(clr.long)
				return f(host, 5), host.Read[clr.string] : function(clr.int)(host, 6)
				""", "generic.lua");
			CollectionAssert.AreEqual(new object[] { "Int32:long", "String:int" }, result.Values);
		}

		[TestMethod]
		public void SavedReferenceSignatureRequiresAReferenceAtInvocation()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk("""
				local add = host.Add : function(ref clr.int, int)
				local sum = host.Add : function(int, int)
				local x = 2
				local ok = pcall(function() add(host, x, 10) end)
				add(host, ref x, 3)
				return ok, x, sum(host, x, 7)
				""", "reference.lua");
			CollectionAssert.AreEqual(new object[] { false, 5, 12 }, result.Values);
		}

		[TestMethod]
		[DataRow("host.Get : function(int)")]
		[DataRow("host.Echo : function(string)")]
		[DataRow("host : function()")]
		public void InvalidSelectorsFailBeforeTheMethodRuns(string expression)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			env["host"] = host;
			var result = env.DoChunk($$"""
				local ok, err = pcall(function() return {{expression}} end)
				return ok, type(err)
				""", "invalid.lua");
			CollectionAssert.AreEqual(new object[] { false, "string" }, result.Values);
			Assert.AreEqual(0, host.Calls);
		}

		[TestMethod]
		public void TransferredMethodsRemainCallableButNewLookupsUseTheCurrentModule()
		{
			using var lua = new Lua();
			var owner = lua.CreateEnvironment(typeof(Host).Assembly);
			var other = lua.CreateEnvironment();
			owner["host"] = other["host"] = new Host();
			other["method"] = owner["method"] = owner.DoChunk("return host.Secret : function()", "get.lua")[0];
			var chunk = lua.CompileChunk("""
				local ok = pcall(function() return host.Secret : function() end)
				return ok, method : function()(host)
				""", "module.lua", null);
			CollectionAssert.AreEqual(new object[] { true, 23 }, chunk.Run(owner).Values);
			CollectionAssert.AreEqual(new object[] { false, 23 }, chunk.Run(other).Values);
			CollectionAssert.AreEqual(new object[] { true, 23 }, chunk.Run(owner).Values);
		}

		[TestMethod]
		public void SignatureTypesAreCheckedEvenWhenTheMethodIsPublic()
		{
			using var lua = new Lua();
			var owner = lua.CreateEnvironment(typeof(Host).Assembly);
			var other = lua.CreateEnvironment();
			owner["host"] = other["host"] = new Host();
			var chunk = lua.CompileChunk("""
				local ok = pcall(function() return host.Identity : function(LuaDLR.Test.SavedSelectorTests.Hidden) end)
				return ok
				""", "signature.lua", null);
			Assert.AreEqual(false, chunk.Run(other)[0]);
			Assert.AreEqual(true, chunk.Run(owner)[0]);
			Assert.AreEqual(false, chunk.Run(other)[0]);
		}

		[TestMethod]
		public void SandboxCanFilterTheSelectedMethod()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var options = new LuaCompileOptions { DynamicSandbox = value => value is LuaMethod ? null : value };
			var chunk = lua.CompileChunk("return host.Echo : function(int)", "sandbox.lua", options);
			CollectionAssert.AreEqual(new object[] { null }, chunk.Run(env).Values);
		}

		[TestMethod]
		[DataRow("function(int string)")]
		[DataRow("function(int,)")]
		[DataRow("function(NoSuchSelectorType)")]
		public void MalformedSignaturesAreRejectedAtParseTime(string signature)
		{
			using var lua = new Lua();
			Assert.ThrowsExactly<LuaParseException>(() => lua.CompileChunk($"return host.Echo : {signature}", "selector.lua", null));
		}
	}
}
