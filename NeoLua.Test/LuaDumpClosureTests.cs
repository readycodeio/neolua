using System;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaDumpClosureTests
	{
		private static object[] Constants(object target)
			=> (object[])Lua.ClosureType.GetField("Constants").GetValue(target);

		private static object[] Locals(object target)
			=> (object[])Lua.ClosureLocalsFieldInfo.GetValue(target);

		private static byte[] Write(Delegate function)
		{
			using var stream = new MemoryStream();
			using var writer = new BinaryWriter(stream);
			LuaDumpClosure.Write(writer, function);
			return stream.ToArray();
		}

		private static object Read(byte[] bytes, Lua lua, Assembly module = null)
		{
			using var reader = new BinaryReader(new MemoryStream(bytes));
			var target = LuaDumpClosure.Read(reader, lua, module);
			Assert.AreEqual(reader.BaseStream.Length, reader.BaseStream.Position);
			return target;
		}

		[TestMethod]
		[DataRow("function(x) return x * 2, x + 1, nil end", "local a,b,c = copy(20); assert(a == 40 and b == 21 and c == nil)")]
		[DataRow("function(x) return x end", "assert(copy('yes') == 'yes')")]
		[DataRow("function(...) return ... end", "assert(select('#',copy(1,nil,2,nil)) == 4)")]
		[DataRow("function(x) if x then return 'yes' else return 'no' end end", "assert(copy(true) == 'yes' and copy(false) == 'no')")]
		[DataRow("function(x) if x > 0 then return -x end return 1.25 end", "assert(copy(5) == -5 and copy(0) == 1.25)")]
		[DataRow("function(x) return x // 2, x / 2, x % 2 end", "local a,b,c = copy(5); assert(a == 2 and b == 2.5 and c == 1)")]
		[DataRow("function() return 1, nil, false, 9999999999, 'text', nil end", "assert(select('#',copy()) == 6 and select(4,copy()) == 9999999999)")]
		[DataRow("function(x) return ~x, x << 1, x & 3 end", "local a,b,c = copy(5); assert(a == -6 and b == 10 and c == 1)")]
		[DataRow("function(x) return x == 1, x ~= 2, not x end", "local a,b,c = copy(1); assert(a and b and not c)")]
		[DataRow("function() end", "assert(select('#',copy()) == 0)")]
		public void RebindsCompilerMethodToDecodedClosure(string source, string check)
		{
			using var sender = new Lua();
			using var receiver = new Lua();
			var function = (Delegate)sender.CreateEnvironment().DoChunk("return " + source, "source.lua")[0];
			var bytes = Write(function);
			var target = Read(bytes, receiver);
			var env = receiver.CreateEnvironment();
			env["copy"] = LuaEmit.RegisterLuaFunction(function.Method.CreateDelegate(function.GetType(), target));
			env.DoChunk(check, "check.lua");
		}

		[TestMethod]
		public void RebuildsFreshSitesAndLoaderModuleWithoutChangingSlotSharing()
		{
			using var sender = new Lua();
			using var receiver = new Lua();
			var function = (Delegate)sender.CreateEnvironment().DoChunk("return function(x) return x + 1, x + 1 end", "math.lua")[0];
			var original = Constants(function.Target);
			// A referenced slot can occur more than once. Also retain distinct
			// references to sites using the same operation.
			var sites = original.OfType<CallSite>().Distinct().ToArray();
			Assert.IsTrue(sites.Length >= 2);
			original[^1] = sites[0];
			var bytes = Write(function);
			var module = typeof(LuaDumpClosureTests).Assembly;
			var first = Read(bytes, receiver, module);
			var second = Read(bytes, receiver);
			var box = (StrongBox<ModuleSlot<Assembly>>)Locals(first).Single();
			Assert.AreSame(module, box.Value.Value);
			Assert.AreNotSame(Locals(function.Target)[0], box);
			Assert.IsNull(((StrongBox<ModuleSlot<Assembly>>)Locals(second).Single()).Value.Value);

			var restored = Constants(first);
			Assert.AreEqual(original.Length, restored.Length);
			for (var i = 0; i < original.Length; i++)
			{
				for (var j = 0; j < i; j++)
					Assert.AreEqual(ReferenceEquals(original[i], original[j]), ReferenceEquals(restored[i], restored[j]));
				if (original[i] is CallSite)
				{
					Assert.AreNotSame(original[i], restored[i]);
					Assert.AreNotSame(Constants(second)[i], restored[i]);
					var wrapper = (LuaModuleBinder)((CallSite)restored[i]).Binder;
					Assert.AreSame(receiver, ((ILuaBinder)wrapper.Binder).Lua);
				}
			}
		}

		[TestMethod]
		public void RejectsUnknownFrameExcessiveCountsAndForwardReferences()
		{
			using var lua = new Lua();
			// A reference may only point to a previously decoded constant.
			Assert.ThrowsExactly<InvalidDataException>(() => Read(new byte[] { 0, 1, 0, 0, 0, 0, 0, 0, 0, 0 }, lua));
			Assert.ThrowsExactly<InvalidDataException>(() => Read(new byte[] { 2, 0, 0, 0, 0 }, lua));
			Assert.ThrowsExactly<InvalidDataException>(() => Read(new byte[] { 0, 255, 255, 255, 127 }, lua));
			Assert.ThrowsExactly<InvalidDataException>(() => Read(new byte[] { 0, 1, 0, 0, 0, 255 }, lua));
		}

		[TestMethod]
		public void RejectsUnknownOperatorsAndMissingModuleSlots()
		{
			using var lua = new Lua();
			Assert.ThrowsExactly<InvalidDataException>(() => Read(new byte[] { 1, 1, 0, 0, 0, 3, 255 }, lua));
			Assert.ThrowsExactly<InvalidDataException>(() => Read(new byte[] { 1, 1, 0, 0, 0, 4, 255 }, lua));
			Assert.ThrowsExactly<InvalidDataException>(() => Read(new byte[] { 0, 1, 0, 0, 0, 4, 0 }, lua));
		}

		[TestMethod]
		public void OnlyDivisionSupportsAnIntegerBinderFlag()
		{
			using var lua = new Lua();
			var function = (Delegate)lua.CreateEnvironment().DoChunk("return function(x) return x + x end", "source.lua")[0];
			var unsupported = new Lua.LuaBinaryOperationBinder(lua, ExpressionType.Add, true);
			Constants(function.Target)[0] = CallSite<Func<CallSite, object, object, Assembly, object>>.Create(new LuaModuleBinder(unsupported));
			Assert.ThrowsExactly<NotSupportedException>(() => Write(function));
		}

		[TestMethod]
		[DataRow("local n = 2; return function(x) return n + x end")]
		[DataRow("return function() return math end")]
		[DataRow("return function(x) return x.member end")]
		[DataRow("return function() return function() return 42 end end")]
		public void RejectsUserCapturesUnsupportedBindersAndNestedCode(string source)
		{
			using var lua = new Lua();
			var function = (Delegate)lua.CreateEnvironment().DoChunk(source, "source.lua")[0];
			Assert.ThrowsExactly<NotSupportedException>(() => Write(function));
		}
	}
}
