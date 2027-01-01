using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Neo.IronLua
{
	// These IDs are part of the dump version. Each denotes one exact, closed
	// CLR symbol. No assembly, type name or metadata token comes from the dump.
	internal static class LuaDumpSymbols
	{
		private static readonly Dictionary<byte, MemberInfo> symbols = CreateTable();
		private static readonly Dictionary<MemberInfo, byte> ids = symbols.ToDictionary(p => p.Value, p => p.Key);

		private static Dictionary<byte, MemberInfo> CreateTable()
		{
			static MethodInfo Helper(string name, params Type[] parameters)
				=> typeof(LuaEmit).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.ExactBinding,
					null, parameters, null);

			var table = new Dictionary<byte, MemberInfo>
			{
				[1] = typeof(object),
				[2] = typeof(object[]),
				[3] = typeof(bool),
				[4] = typeof(string),
				[5] = typeof(double),
				[6] = typeof(float),
				[7] = typeof(LuaInteger),
				[8] = typeof(LuaResult),
				[9] = typeof(LuaVarArg),
				[10] = typeof(StrongBox<ModuleSlot<Assembly>>),
				[11] = Lua.ClosureType.GetField("Constants"),
				[12] = Lua.ClosureLocalsFieldInfo,
				[13] = typeof(StrongBox<ModuleSlot<Assembly>>).GetField("Value"),
				[14] = typeof(ModuleSlot<Assembly>).GetField("Value"),
				[15] = typeof(LuaResult).GetConstructor(new[] { typeof(object) }),
				[16] = typeof(LuaResult).GetConstructor(new[] { typeof(object[]) }),
				[17] = typeof(LuaResult).GetProperty(nameof(LuaResult.Empty)).GetMethod,
				[18] = typeof(LuaVarArg).GetConstructor(new[] { typeof(object[]) }),
				[19] = typeof(LuaVarArg).GetProperty(nameof(LuaVarArg.Values)).GetMethod,
				// IDs 20 through 28 are assigned below.
				[29] = typeof(short),
				[30] = typeof(int),
				[31] = typeof(long),
				[32] = typeof(object).GetMethod(nameof(object.ReferenceEquals)),
				[33] = typeof(LuaInteger).GetConstructor(new[] { typeof(long) }),
				[34] = typeof(LuaInteger).GetField(nameof(LuaInteger.Value)),
				[35] = typeof(Math).GetMethod(nameof(Math.Pow), new[] { typeof(double), typeof(double) }),
				[36] = Helper("LuaFloorDivide", typeof(int), typeof(int)),
				[37] = Helper("LuaFloorDivide", typeof(long), typeof(long)),
				[38] = Helper("LuaFloorDivide", typeof(float), typeof(float)),
				[39] = Helper("LuaFloorDivide", typeof(double), typeof(double)),
				[40] = Helper("LuaModulo", typeof(long), typeof(long)),
				[41] = Helper("LuaModulo", typeof(float), typeof(float)),
				[42] = Helper("LuaModulo", typeof(double), typeof(double)),
				[43] = Helper("LuaShift", typeof(long), typeof(long), typeof(int), typeof(bool)),
				[44] = Helper("LuaShift", typeof(double), typeof(long), typeof(int), typeof(bool)),
				[45] = Helper("LuaShift", typeof(long), typeof(double), typeof(int), typeof(bool)),
				[46] = Helper("LuaShift", typeof(double), typeof(double), typeof(int), typeof(bool)),
				[47] = typeof(ILuaValues),
				[48] = Helper("GetArgument", typeof(ILuaValues), typeof(int)),
				[49] = typeof(LuaDeconstruction).GetMethod(nameof(LuaDeconstruction.ExpandAssignment), BindingFlags.NonPublic | BindingFlags.Static,
					null, new[] { typeof(object), typeof(int), typeof(Assembly) }, null),
				[50] = Lua.ResultFromValueMethodInfo,
				[51] = typeof(LuaDeconstruction).GetMethod(nameof(LuaDeconstruction.ExpandAssignment), BindingFlags.NonPublic | BindingFlags.Static,
					null, new[] { typeof(object), typeof(int), typeof(Assembly), typeof(LuaExtensionRegistry) }, null),
				[52] = typeof(LuaExtensionRegistry),
			};
			void AddSite<T>(byte id) where T : Delegate
			{
				table.Add(id, typeof(CallSite<T>));
				table.Add((byte)(id + 1), typeof(CallSite<T>).GetField(nameof(CallSite<T>.Target)));
				table.Add((byte)(id + 2), typeof(T).GetMethod("Invoke"));
			}
			AddSite<Func<CallSite, object, bool>>(20);
			AddSite<Func<CallSite, object, Assembly, object>>(23);
			AddSite<Func<CallSite, object, object, Assembly, object>>(26);
			return table;
		}

		internal static void Write(BinaryWriter writer, MemberInfo member)
		{
			if (!ids.TryGetValue(member, out var id))
				throw new NotSupportedException();
			writer.Write(id);
		}

		internal static T Read<T>(BinaryReader reader) where T : MemberInfo
			=> symbols.TryGetValue(reader.ReadByte(), out var member) && member is T symbol
				? symbol : throw new InvalidDataException();
	}
}
