using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;
using Counter = LuaDLR.Test.StructMemberTests.Counter;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaArgumentTests
	{
		[TestMethod]
		public void ByValueGuardsTheSnapshotButAllowsAnExplicitClone()
		{
			using var lua = new Lua();
			var callback = lua.CreateEnvironment().DoChunk("""
				return function(c)
					local ok, message = pcall(function() c:Increment() end)
					local copy = clone(c)
					copy:Increment()
					return ok, message, c:ReadValue(), copy.Value
				end
				""", "callback.lua")[0];

			var value = new Counter { Value = 6 };
			var argument = LuaArgument.ByValue(value);
			value.Increment();
			var result = (LuaResult)Lua.RtInvoke(callback, argument);
			Assert.AreEqual(false, result[0]);
			StringAssert.Contains((string)result[1], "Increment");
			Assert.AreEqual(6, result[2]);
			Assert.AreEqual(7, result[3]);
		}

		[TestMethod]
		public void ByReferencePreservesBoxIdentityAndExistingSnapshotPermissions()
		{
			using var lua = new Lua();
			var callback = lua.CreateEnvironment().DoChunk("""
				return function(c)
					local ok = pcall(function() c.Value = c.Value + 1 end)
					return ok, c
				end
				""", "boxes.lua")[0];
			object box = new Counter();
			var snapshot = LuaStruct.Box(new Counter());

			foreach (var target in new[] { box, snapshot, box, snapshot })
			{
				var result = (LuaResult)Lua.RtInvoke(callback, LuaArgument.ByReference(target));
				Assert.AreEqual(target == box, result[0]);
				Assert.AreSame(target, result[1]);
			}
			Assert.AreEqual(2, ((Counter)box).Value);
			Assert.AreEqual(0, ((Counter)snapshot).Value);
		}

		[TestMethod]
		public void ByReferenceSharesAClassInstanceAlongsideScalars()
		{
			using var lua = new Lua();
			var callback = lua.CreateEnvironment().DoChunk("""
				return function(t, key, value)
					t[key] = value
					return t, value
				end
				""", "table.lua")[0];
			var table = new LuaTable();
			var result = (LuaResult)Lua.RtInvoke(callback, LuaArgument.ByReference(table), "answer", 42);
			Assert.AreSame(table, result[0]);
			Assert.AreEqual(42, table["answer"]);
			Assert.AreEqual(42, result[1]);
		}

		[TestMethod]
		public void ImplicitArgumentsPreserveClrTypes()
		{
			using var lua = new Lua();
			var echo = lua.CreateEnvironment().DoChunk("return function(x) return x end", "echo.lua")[0];
			foreach (var (argument, expected) in new (LuaArgument, object)[]
			{
				(true, true), ('a', 'a'), ("text", "text"),
				((sbyte)-1, (sbyte)-1), ((byte)2, (byte)2), ((short)-3, (short)-3), ((ushort)4, (ushort)4),
				(5, 5), (6u, 6u), (7L, 7L), (ulong.MaxValue, ulong.MaxValue),
				((nint)8, (nint)8), ((nuint)9, (nuint)9), (1.5f, 1.5f), (2.5, 2.5), (3.5m, 3.5m)
			})
				Assert.AreEqual(expected, ((LuaResult)Lua.RtInvoke(echo, argument))[0]);
		}

		[TestMethod]
		public void NullArgumentArrayMeansNoArgumentsAndDefaultArgumentMeansOneNil()
		{
			using var lua = new Lua();
			var echo = lua.CreateEnvironment().DoChunk("return function(...) return ... end", "varargs.lua")[0];
			Assert.AreEqual(0, ((LuaResult)Lua.RtInvoke(echo)).Count);
			Assert.AreEqual(0, ((LuaResult)Lua.RtInvoke(echo, null)).Count);
			foreach (var nil in new LuaArgument[] { default, (string)null, LuaArgument.ByReference<object>(null) })
			{
				var result = (LuaResult)Lua.RtInvoke(echo, nil);
				Assert.AreEqual(1, result.Count);
				Assert.IsNull(result[0]);
			}
		}
	}
}
