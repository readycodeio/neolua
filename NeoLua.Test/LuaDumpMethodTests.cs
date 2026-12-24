using System;
using System.IO;
using System.Reflection.Emit;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaDumpMethodTests
	{
		[TestMethod]
		[DataRow("function(x) return x * 2, x + 1, nil end", "local a,b,c = copy(20); assert(a == 40 and b == 21 and c == nil and select('#',copy(20)) == 3)")]
		[DataRow("function(x) return x end", "assert(copy('yes') == 'yes')")]
		[DataRow("function(...) return (...) end", "assert(copy(2, 3) == 2 and select('#',copy(2,3)) == 1)")]
		[DataRow("function(...) local x,y=... return x,y end", "local x,y=copy(nil,3); assert(x == nil and y == 3)")]
		[DataRow("function(...) return ... end", "assert(select('#',copy(1,nil,2,nil)) == 4)")]
		[DataRow("function(a,b,c,d,...) return a,nil,d,... end", "assert(select('#',copy(1,2,3,4,5,nil)) == 5)")]
		[DataRow("function(x) if x then return 'yes' else return 'no' end end", "assert(copy(true) == 'yes' and copy(false) == 'no')")]
		[DataRow("function(x) if x > 0 then return -x end return 1.25 end", "assert(copy(5) == -5 and copy(0) == 1.25)")]
		[DataRow("function(x) local y = x + 1; return y / 2, y - x, y % 3 end", "local a,b,c = copy(4); assert(a == 2.5 and b == 1 and c == 2)")]
		[DataRow("function() return 1, nil, false, 9999999999, 'text', nil end", "assert(select('#',copy()) == 6 and select(4,copy()) == 9999999999)")]
		[DataRow("function() end", "assert(select('#',copy()) == 0)")]
		[DataRow("function(x) return x == 1, x ~= 2, not x end", "local a,b,c = copy(1); assert(a and b and not c)")]
		[DataRow("function(x) return 2.5 * x, x + 1.5 end", "local a,b = copy(2); assert(a == 5 and b == 3.5)")]
		[DataRow("function(x) while x > 0 do x = x - 1 end return x end", "assert(copy(3) == 0)")]
		[DataRow("function(x) return x + 1, x + 1, x + 1, x + 1, x + 1 end", "assert(select(5,copy(4)) == 5)")]
		[DataRow("function(x) return x // 2, x / 2, x % 2 end", "local a,b,c = copy(5); assert(a == 2 and b == 2.5 and c == 1)")]
		[DataRow("function(x) return x and x + 1 or 42 end", "assert(copy(5) == 6 and copy(false) == 42)")]
		[DataRow("function(x) return x == nil, x ~= nil, not not x end", "local a,b,c = copy(false); assert(not a and b and not c)")]
		[DataRow("function(x) local a,b,c,d,e = x,x,x,x,x; return a,b,c,d,e end", "assert(select(5,copy(3))==3)")]
		[DataRow("function(x) return x & 7, x | 8, x >> 2, ~x end", "local a,b,c,d=copy(6); assert(a==6 and b==14 and c==1 and d==-7)")]
		[DataRow("function(x) if x == nil then return 42 elseif x < 0 then return -1 else return x end end", "assert(copy(nil)==42 and copy(-1)==-1 and copy(1)==1)")]
		[DataRow("function(x) local n=0; for i=1,x do n=n+i end return n end", "assert(copy(4)==10)")]
		[DataRow("function() return -1, 1 + 2, 1 - 2, 1 * 2, 5 / 2, 5 // 2, 5 % 2, 2 ^ 3, 5 & 2, 5 | 2, 5 ~ 2, 5 >> 2, 5 << 2, ~5 end", "assert(select(8,copy())==8)")]
		[DataRow("function() return 1.5 / 2, 5.5 // 2.5, 5.5 % 2.5, 2.0 ^ 3.0, 5.0 < 2.0, -1.5, 2 == 2, 2 >= 0 end", "assert(select(4,copy())==8)")]
		public void RoundTripsCompilerOutput(string source, string check)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var function = (Delegate)env.DoChunk("return " + source, "source.lua")[0];
			using var stream = new MemoryStream();
			using var writer = new BinaryWriter(stream);
			LuaDumpMethod.Write(writer, function.Method, false);
			stream.Position = 0;
			var method = LuaDumpMethod.Read(new BinaryReader(stream), function.Target);
			Assert.AreEqual(stream.Length, stream.Position);
			Assert.AreEqual(function.Method.Name, method.Name);
			env["copy"] = LuaEmit.RegisterLuaFunction(method.CreateDelegate(function.GetType(), function.Target));
			env.DoChunk(check, "check.lua");
		}

		[TestMethod]
		[DataRow(LuaIntegerType.Int16, LuaFloatType.Float)]
		[DataRow(LuaIntegerType.Int32, LuaFloatType.Float)]
		[DataRow(LuaIntegerType.Int64, LuaFloatType.Double)]
		public void NumericSettingsAndStrippedNames(LuaIntegerType integer, LuaFloatType floating)
		{
			using var lua = new Lua(integer, floating);
			var env = lua.CreateEnvironment();
			var function = (Delegate)env.DoChunk("local function original(x) return x*2, x+1, 1.25+2.5, 9999999999 end return original", "source.lua")[0];
			using var stream = new MemoryStream();
			using var writer = new BinaryWriter(stream);
			LuaDumpMethod.Write(writer, function.Method, true);
			stream.Position = 0;
			var method = LuaDumpMethod.Read(new BinaryReader(stream), function.Target);
			Assert.AreEqual("lua", method.Name);
			env["copy"] = LuaEmit.RegisterLuaFunction(method.CreateDelegate(function.GetType(), function.Target));
			env.DoChunk("local a,b,c,d=copy(20); assert(a==40 and b==21 and c==3.75 and d==9999999999)", "check.lua");
		}

		[TestMethod]
		[DataRow("local n = 1; return function() return n end")]
		[DataRow("return function(x : string) return x end")]
		[DataRow("return function(x) local v <close> = x; return x end")]
		[DataRow("return function(n) return function() return n end end")]
		public void RejectsUnsupportedMethods(string source)
		{
			using var lua = new Lua();
			var function = (Delegate)lua.CreateEnvironment().DoChunk(source, "source.lua")[0];
			using var writer = new BinaryWriter(new MemoryStream());
			Assert.ThrowsExactly<NotSupportedException>(() => LuaDumpMethod.Write(writer, function.Method, false));
		}

		[TestMethod]
		[DataRow("function() return 42 end", "function() end")]
		[DataRow("function(x) return x and true end", "function() return 1, 2 end")]
		[DataRow("function(x) return x + 1 end", "function() return 1, 2, 3 end")]
		public void RejectsMismatchedClosure(string source, string replacement)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var f = (Delegate)env.DoChunk("return " + source, "source.lua")[0];
			var wrong = (Delegate)env.DoChunk("return " + replacement, "wrong.lua")[0];
			using var stream = new MemoryStream();
			using var writer = new BinaryWriter(stream);
			LuaDumpMethod.Write(writer, f.Method, true);
			stream.Position = 0;
			Assert.ThrowsExactly<InvalidDataException>(() => LuaDumpMethod.Read(new BinaryReader(stream), wrong.Target));
		}

		[TestMethod]
		public void RejectsMalformedInstructions()
		{
			void Reject(OpCode opcode, int operand)
			{
				using var stream = new MemoryStream();
				using var writer = new BinaryWriter(stream);
				writer.Write(0); // empty name
				LuaDumpSymbols.Write(writer, typeof(LuaResult));
				writer.Write((byte)0); // no visible parameters
				writer.Write(true);
				writer.Write((ushort)0); // no locals
				writer.Write(1); // instruction count
				writer.Write(opcode.Value);
				writer.Write(operand);
				stream.Position = 0;
				Assert.ThrowsExactly<InvalidDataException>(() => LuaDumpMethod.Read(new BinaryReader(stream)), opcode.Name);
			}
			Reject(OpCodes.Br, 1);
			Reject(OpCodes.Switch, int.MaxValue);
			Reject(OpCodes.Ldloc_0, 0);
			Reject(OpCodes.Ldarg_S, 1);
			Reject(OpCodes.Ldstr, int.MaxValue);
			Reject(OpCodes.Ldfld, byte.MaxValue);
			Reject(OpCodes.Call, 1); // type symbol in place of a method
			Reject(OpCodes.Calli, 0);
		}

	}
}
