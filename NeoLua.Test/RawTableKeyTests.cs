using System;
using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class RawTableKeyTests
	{
		[TestMethod]
		public void CollidingIntegerDoesNotInvokeTableEquality()
		{
			var calls = 0;
			var key = new LuaTable { MetaTable = new LuaTable() };
			key.MetaTable["__eq"] = new Func<object, object, bool>((a, b) => { calls++; return true; });
			// A negative integer stays in the hash part and loses its sign bit when hashed.
			var integer = int.MinValue | RuntimeHelpers.GetHashCode(key);
			var t = new LuaTable { [key] = "table" };

			Assert.IsNull(LuaGlobal.LuaRawGet(t, integer));
			Assert.IsFalse(t.ContainsKey(integer));
			t[integer] = "integer";
			Assert.AreEqual("table", t[key]);
			Assert.AreEqual("integer", t[integer]);
			LuaGlobal.LuaRawSet(t, integer, null);
			Assert.IsFalse(t.ContainsKey(integer));
			Assert.AreEqual("table", t[key]);
			Assert.AreEqual(0, calls);
		}

		private sealed record HostKey
		{
			public int Value { get; set; }
		}

		[TestMethod]
		public void EqualHostObjectsKeepIndependentEntries()
		{
			var first = new HostKey();
			var second = new HostKey();
			var t = new LuaTable { [first] = 1, [second] = 2 };
			Assert.AreEqual(1, t[first]);
			Assert.AreEqual(2, t[second]);
		}

		[TestMethod]
		public void ChangingHostHashCodeKeepsTheSameKey()
		{
			var first = new HostKey();
			var second = new HostKey();
			var t = new LuaTable { [first] = "before", [second] = "before" };
			var key = (HostKey)t.NextKey(null);
			var other = ReferenceEquals(key, first) ? second : first;
			key.Value++;
			Assert.IsTrue(t.ContainsKey(key));
			Assert.AreEqual("before", t[key]);
			Assert.AreSame(other, t.NextKey(key));
			t[key] = "after";
			key.Value--;
			Assert.AreEqual("after", t[key]);
		}
	}
}
