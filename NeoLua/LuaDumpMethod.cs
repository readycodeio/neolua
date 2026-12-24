using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using ReadyM.Emit;
using ReadyM.Emit.Compile;

namespace Neo.IronLua
{
	// For authenticated compiler output only. This is a closed subset of IL,
	// not a verifier for arbitrary method bodies.
	internal static class LuaDumpMethod
	{
		private const int MaxParameters = 16; // Func<...> arguments, excluding Closure.
		private const int MaxInstructions = 131072;
		private static readonly Dictionary<short, OpCode> opcodes = new[]
		{
			OpCodes.Nop, OpCodes.Dup, OpCodes.Pop, OpCodes.Ret, OpCodes.Ldnull,
			OpCodes.Ldarg_0, OpCodes.Ldarg_1, OpCodes.Ldarg_2, OpCodes.Ldarg_3,
			OpCodes.Ldarg, OpCodes.Ldarg_S, OpCodes.Starg, OpCodes.Starg_S,
			OpCodes.Ldloc_0, OpCodes.Ldloc_1, OpCodes.Ldloc_2, OpCodes.Ldloc_3,
			OpCodes.Stloc_0, OpCodes.Stloc_1, OpCodes.Stloc_2, OpCodes.Stloc_3,
			OpCodes.Ldloc, OpCodes.Ldloc_S, OpCodes.Stloc, OpCodes.Stloc_S,
			OpCodes.Ldc_I4_M1, OpCodes.Ldc_I4_0, OpCodes.Ldc_I4_1, OpCodes.Ldc_I4_2,
			OpCodes.Ldc_I4_3, OpCodes.Ldc_I4_4, OpCodes.Ldc_I4_5, OpCodes.Ldc_I4_6,
			OpCodes.Ldc_I4_7, OpCodes.Ldc_I4_8, OpCodes.Ldc_I4_S, OpCodes.Ldc_I4,
			OpCodes.Ldc_I8, OpCodes.Ldc_R4, OpCodes.Ldc_R8, OpCodes.Ldstr,
			OpCodes.Ldloca, OpCodes.Ldloca_S, OpCodes.Conv_I2, OpCodes.Conv_I4, OpCodes.Conv_I8,
			OpCodes.Conv_R4, OpCodes.Conv_R8, OpCodes.Add, OpCodes.Sub, OpCodes.Mul, OpCodes.Div,
			OpCodes.Rem, OpCodes.Neg, OpCodes.And, OpCodes.Or, OpCodes.Xor, OpCodes.Not,
			OpCodes.Ceq, OpCodes.Cgt, OpCodes.Clt, OpCodes.Cgt_Un, OpCodes.Clt_Un,
			OpCodes.Br, OpCodes.Brtrue, OpCodes.Brfalse, OpCodes.Switch,
			OpCodes.Newarr, OpCodes.Stelem_Ref, OpCodes.Ldelem_Ref, OpCodes.Castclass,
			OpCodes.Box, OpCodes.Unbox_Any, OpCodes.Newobj, OpCodes.Ldfld, OpCodes.Ldflda,
			OpCodes.Call, OpCodes.Callvirt,
		}.ToDictionary(op => op.Value);

		internal static void Write(BinaryWriter writer, MethodInfo method, bool strip)
		{
			if (method is not DynamicMethod || method.ReturnType != typeof(LuaResult))
				throw new NotSupportedException();

			var body = ILMethod.Read(method).body;
			var count = body.GetParamCount() - 1;
			if ((uint)count > MaxParameters || body.GetParamType(body.GetParam(0)).ToType(out _) != Lua.ClosureType
				|| body.GetExcClauseCount() != 0 || body.GetLocalVarCount() > ushort.MaxValue
				|| body.GetInstrCount() > MaxInstructions)
				throw new NotSupportedException();

			WriteString(writer, strip ? "lua" : method.Name);
			LuaDumpSymbols.Write(writer, method.ReturnType);
			writer.Write((byte)count);
			for (var i = 1; i <= count; i++)
			{
				var type = body.GetParamType(body.GetParam(i)).ToType(out _);
				if (!ValidParameter(type, i, count))
					throw new NotSupportedException();
				LuaDumpSymbols.Write(writer, type);
			}
			writer.Write(body.InitLocals);
			writer.Write((ushort)body.GetLocalVarCount());
			for (var i = 0; i < body.GetLocalVarCount(); i++)
			{
				var local = body.GetLocalVar(i);
				LuaDumpSymbols.Write(writer, body.GetLocalVarType(local).ToType(out _));
				writer.Write(body.IsPinned(local));
			}
			writer.Write(body.GetInstrCount());
			for (var i = 0; i < body.GetInstrCount(); i++)
				WriteInstruction(writer, body, body.GetInstr(i));
		}

		private static bool ValidParameter(Type type, int index, int count)
			=> type == typeof(object) || index == count && type == typeof(object[]);

		private static void WriteInstruction(BinaryWriter writer, ILBody body, InstructionStruct instruction)
		{
			var op = InstrUtils.LongBranch(instruction.opcode);
			if (!opcodes.ContainsKey(op.Value))
				throw new NotSupportedException();

			writer.Write(op.Value);
			switch (op.OperandType)
			{
				case OperandType.InlineNone: break;
				case OperandType.InlineI: writer.Write(instruction.intValue); break;
				case OperandType.ShortInlineI: writer.Write(instruction.sbyteValue); break;
				case OperandType.InlineI8: writer.Write(instruction.longValue); break;
				case OperandType.InlineR: writer.Write(instruction.doubleValue); break;
				case OperandType.ShortInlineR: writer.Write(instruction.floatValue); break;
				case OperandType.InlineString: WriteString(writer, instruction.strValue); break;
				case OperandType.InlineVar:
				case OperandType.ShortInlineVar:
					writer.Write(instruction.hasLocalVarValue ? instruction.localIndexValue : instruction.paramIndexValue);
					break;
				case OperandType.InlineBrTarget:
					writer.Write(body.GetLabelOffset(instruction.labelValue));
					break;
				case OperandType.InlineSwitch:
					var labels = instruction.labelArrayValue;
					if (labels.Length > MaxInstructions)
						throw new NotSupportedException();
					writer.Write(labels.Length);
					foreach (var label in labels)
						writer.Write(body.GetLabelOffset(label));
					break;
				default:
					LuaDumpSymbols.Write(writer, instruction.memberValue);
					break;
			}
		}

		internal static DynamicMethod Read(BinaryReader reader, object target = null)
		{
			var name = ReadString(reader);
			var result = LuaDumpSymbols.Read<Type>(reader);
			var count = reader.ReadByte();
			if (result != typeof(LuaResult) || count > MaxParameters)
				throw new InvalidDataException();

			var method = new ILMethod(null, null);
			var body = method.body;
			var parameters = new Type[count + 1];
			parameters[0] = Lua.ClosureType;
			for (var i = 1; i <= count; i++)
			{
				parameters[i] = LuaDumpSymbols.Read<Type>(reader);
				if (!ValidParameter(parameters[i], i, count))
					throw new InvalidDataException();
			}
			foreach (var parameter in parameters)
				body.AddParam(new TypeStruct(parameter));

			body.InitLocals = ReadFlag(reader);
			var locals = reader.ReadUInt16();
			for (var i = 0; i < locals; i++)
				body.AddLocalVar(new TypeStruct(LuaDumpSymbols.Read<Type>(reader)), ReadFlag(reader));

			// Preallocate one label per instruction so both forward and backward
			// edges can be resolved immediately, independent of the original labels.
			var length = ReadCount(reader, sizeof(short), MaxInstructions);
			if (length == 0)
				throw new InvalidDataException();
			for (var i = 0; i < length; i++)
				body.AddInstr(default);
			for (var i = 0; i < length; i++)
				body.SetInstr(i, ReadInstruction(reader, body));

			ValidateSlots(body, target);
			return ReflectionWriter.WriteDynamicMethod(name, result, parameters, method, typeof(Lua).Module);
		}

		// In this subset the only reference-array loads are closure slots.
		// The expression compiler always follows a literal index with ldelem.ref
		// and a cast (or unbox for a Lua integer).
		private static void ValidateSlots(ILBody body, object target)
		{
			var constants = LuaDumpClosure.Constants(target);
			var locals = LuaDumpClosure.Locals(target);
			for (var i = 0; i < body.GetInstrCount(); i++)
			{
				var instruction = body.GetInstr(i);
				if (instruction.opcode != OpCodes.Ldelem_Ref)
					continue;
				if (i == 0 || i + 1 == body.GetInstrCount())
					throw new InvalidDataException();

				var load = body.GetInstr(i - 1);
				var cast = body.GetInstr(i + 1);
				if (cast.opcode != OpCodes.Castclass && cast.opcode != OpCodes.Unbox_Any)
					throw new InvalidDataException();
				var index = load.opcode == OpCodes.Ldc_I4 ? load.intValue
					: load.opcode == OpCodes.Ldc_I4_S ? load.sbyteValue
					: load.opcode.Value >= OpCodes.Ldc_I4_0.Value && load.opcode.Value <= OpCodes.Ldc_I4_8.Value
						? load.opcode.Value - OpCodes.Ldc_I4_0.Value : -1;
				var slots = cast.typeValue == typeof(StrongBox<ModuleSlot<Assembly>>) ? locals : constants;
				if (slots == null || (uint)index >= slots.Length || slots[index]?.GetType() != cast.typeValue)
					throw new InvalidDataException();
			}
		}

		private static InstructionStruct ReadInstruction(BinaryReader reader, ILBody body)
		{
			if (!opcodes.TryGetValue(reader.ReadInt16(), out var op))
				throw new InvalidDataException();

			LabelHandle Target() => body.GetLabel(ReadIndex(reader, body.GetInstrCount()));
			switch (op.OperandType)
			{
				case OperandType.InlineNone:
					if (op.Value >= OpCodes.Ldarg_0.Value && op.Value <= OpCodes.Ldarg_3.Value
						&& op.Value - OpCodes.Ldarg_0.Value >= body.GetParamCount())
						throw new InvalidDataException();
					if (InstrUtils.TargetsLocalVar(op) && (op.Value - OpCodes.Ldloc_0.Value) % 4 >= body.GetLocalVarCount())
						throw new InvalidDataException();
					return new InstructionStruct(op);
				case OperandType.InlineI: return new InstructionStruct(op, reader.ReadInt32());
				case OperandType.ShortInlineI: return new InstructionStruct(op, reader.ReadSByte());
				case OperandType.InlineI8: return new InstructionStruct(op, reader.ReadInt64());
				case OperandType.InlineR: return new InstructionStruct(op, reader.ReadDouble());
				case OperandType.ShortInlineR: return new InstructionStruct(op, reader.ReadSingle());
				case OperandType.InlineString: return new InstructionStruct(op, ReadString(reader));
				case OperandType.InlineType: return new InstructionStruct(op, LuaDumpSymbols.Read<Type>(reader));
				case OperandType.InlineField: return new InstructionStruct(op, LuaDumpSymbols.Read<FieldInfo>(reader));
				case OperandType.InlineMethod:
					return op == OpCodes.Newobj
						? new InstructionStruct(op, LuaDumpSymbols.Read<ConstructorInfo>(reader))
						: new InstructionStruct(op, LuaDumpSymbols.Read<MethodInfo>(reader));
				case OperandType.InlineVar:
				case OperandType.ShortInlineVar:
					return InstrUtils.TargetsLocalVar(op)
						? new InstructionStruct(op, body.GetLocalVar(ReadIndex(reader, body.GetLocalVarCount())))
						: new InstructionStruct(op, body.GetParam(ReadIndex(reader, body.GetParamCount())));
				case OperandType.InlineBrTarget:
					return new InstructionStruct(op, Target());
				case OperandType.InlineSwitch:
					var labels = new LabelHandle[ReadCount(reader, sizeof(int), MaxInstructions)];
					for (var i = 0; i < labels.Length; i++)
						labels[i] = Target();
					return new InstructionStruct(op, labels);
				default: throw new InvalidDataException();
			}
		}

		private static int ReadIndex(BinaryReader reader, int count)
		{
			var index = reader.ReadInt32();
			return (uint)index < count ? index : throw new InvalidDataException();
		}

		private static int ReadCount(BinaryReader reader, int itemSize, int limit)
		{
			var count = reader.ReadInt32();
			if ((uint)count > limit || count > (reader.BaseStream.Length - reader.BaseStream.Position) / itemSize)
				throw new InvalidDataException();
			return count;
		}

		private static bool ReadFlag(BinaryReader reader)
			=> reader.ReadByte() switch { 0 => false, 1 => true, _ => throw new InvalidDataException() };

		// Preserve UTF-16 code units, including unpaired surrogates in Lua strings.
		private static void WriteString(BinaryWriter writer, string value)
		{
			writer.Write(value.Length);
			foreach (var c in value)
				writer.Write((ushort)c);
		}

		private static string ReadString(BinaryReader reader)
			=> string.Create(ReadCount(reader, sizeof(char), int.MaxValue), reader, static (chars, input) =>
			{
				for (var i = 0; i < chars.Length; i++)
					chars[i] = (char)input.ReadUInt16();
			});
	}
}
