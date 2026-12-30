using System;
using System.Collections;
using System.Collections.Generic;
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

		public static void Pair<T, U>(IEnumerable<U> values) where T : struct
			=> throw new AssertFailedException("Selecting a method must not invoke it.");

		[TestMethod]
		public void HostsResolveAnOpenSignatureWithSomeTypesSupplied()
		{
			var pair = typeof(LuaHostTests).GetMethod(nameof(Pair));
			object[] args = { new List<int>() };
			Assert.IsNull(Lua.RtResolveOverload(new[] { pair }, args));
			Assert.IsNull(Lua.RtResolveOverload(new[] { pair }, args, new[] { typeof(string) }));
			Assert.AreEqual(pair.MakeGenericMethod(typeof(byte), typeof(int)),
				Lua.RtResolveOverload(new[] { pair }, args, new[] { typeof(byte) }));
		}

		[TestMethod]
		public void HostsResolveConstructorsByParameterType()
		{
			var constructors = typeof(Version).GetConstructors();
			Assert.AreEqual(typeof(Version).GetConstructor(new[] { typeof(int), typeof(int) }),
				Lua.RtResolveOverload(constructors, new object[] { 1, 2 }));
		}

		private sealed class Rows : ILuaEnumerable
		{
			public IEnumerator GetEnumerator() => Enumerate().GetEnumerator();

			private static IEnumerable<LuaResult> Enumerate()
			{
				yield return new LuaResult(2, 7);
				yield return new LuaResult(3, 5);
			}
		}

		[TestMethod]
		public void HostResultRowsUseNormalLuaLoopAssignment()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["rows"] = new Rows();
			var result = env.DoChunk("""
				local total = 0
				for a,b,c in rows do
					assert(c == nil)
					total = total + a*b
				end
				for a in rows do return total, a end
				""", "rows.lua");
			Assert.AreEqual(2, result.Count);
			Assert.AreEqual(29, Convert.ToInt32(result[0]));
			Assert.AreEqual(2, result[1]);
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
