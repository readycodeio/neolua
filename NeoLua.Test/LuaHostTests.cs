using System.Collections;
using System.Dynamic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaHostTests
	{
		public class Counter
		{
			public void Add(int delta, ref int a, ref int b)
			{
				a += delta;
				b += a;
			}
		}

		private sealed class Host : DynamicObject, ILuaMethodProvider, ILuaEnumerable
		{
			public IEnumerator GetEnumerator() => new[] { 1, 2 }.GetEnumerator();

			public override bool TryInvoke(InvokeBinder binder, object[] args, out object result)
				=> throw new AssertFailedException("Iteration must not invoke the host.");

			public ILuaMethod ResolveMethod(string name) => new LuaMethod(new Counter(), typeof(Counter).GetMethod(name));
			public object Unwrap(object value) => (int)value + 1;
			public object Wrap(object value) => value;
		}

		[TestMethod]
		public void HostsCanOptInToIterationAndBindAliasedReferences()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk("""
				local n = 0
				for delta in host do
					host:Add(delta, ref n, ref n)
				end
				return n == 14
				""", "host.lua");
			Assert.AreEqual(true, result[0]);
		}
	}
}
