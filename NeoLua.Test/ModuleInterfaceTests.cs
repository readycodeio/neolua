using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class ModuleInterfaceTests : TestHelper
	{
		public interface IReceiver
		{
			string Echo(object value);
			internal string Echo(string value) => "internal";
		}

		public sealed class Receiver : IReceiver
		{
			string IReceiver.Echo(object value) => "explicit";
			public string Echo(object value) => "concrete";
		}

		public sealed class ReceiverTable : LuaTable, IReceiver
		{
			string IReceiver.Echo(object value) => "explicit";
		}

		public sealed class Source(IReceiver receiver)
		{
			public int Reads { get; private set; }
			public IReceiver Target { get { Reads++; return receiver; } }
		}

		[TestMethod]
		public void DynamicArgumentsPreserveTheDeclaredInterfaceAndModule()
		{
			using var lua = new Lua();
			var chunk = lua.CompileChunk("""
				local source : LuaDLR.Test.ModuleInterfaceTests.Source = host
				local calls = 0
				local function argument() calls = calls + 1; return 'x' end
				local result = source.Target:Echo(argument())
				return result, source.Reads, calls
				""", "interface.lua", null);
			var own = lua.CreateEnvironment(typeof(Receiver).Assembly);
			var other = lua.CreateEnvironment();
			foreach (var env in new[] { other, own, other })
			{
				env["host"] = new Source(new Receiver());
				TestResult(chunk.Run(env), env == own ? "internal" : "explicit", 1, 1);
			}
		}

		[TestMethod]
		public void InterfaceTypedTablesStillCaptureMethodAndSelfBeforeArguments()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new ReceiverTable();
			TestResult(env.DoChunk("""
				local target : LuaDLR.Test.ModuleInterfaceTests.IReceiver = host
				function host:Echo(x) return self == host, x end
				local function argument() host.Echo = nil; return 'x' end
				return target:Echo(argument())
				""", "table.lua"), true, "x");
		}
	}
}
