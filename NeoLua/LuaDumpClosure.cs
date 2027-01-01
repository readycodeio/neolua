using System;
using System.Collections.Generic;
using System.IO;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Neo.IronLua
{
	// Expression-tree constants are indexed by the emitted IL. Ordinary CLR
	// literals live in that IL. Only boxed Lua integers and DLR sites need recipes.
	internal static class LuaDumpClosure
	{
		private const int MaxConstants = 4096;
		private static readonly FieldInfo constantsField = Lua.ClosureType.GetField("Constants");

		private enum Recipe : byte { Reference, Integer, Truth, Unary, Binary, Extensions }

		// Positions are wire IDs. Integer division has the same DLR operation as
		// ordinary division, with a separate flag on the NeoLua binder.
		private static readonly ExpressionType[] unary = { ExpressionType.Negate, ExpressionType.OnesComplement };
		private static readonly ExpressionType[] binary =
		{
			ExpressionType.Add, ExpressionType.Subtract, ExpressionType.Multiply,
			ExpressionType.Divide, Lua.IntegerDivide, ExpressionType.Modulo, ExpressionType.Power,
			ExpressionType.And, ExpressionType.Or, ExpressionType.ExclusiveOr,
			ExpressionType.LeftShift, ExpressionType.RightShift,
			ExpressionType.Equal, ExpressionType.NotEqual, ExpressionType.LessThan,
			ExpressionType.LessThanOrEqual, ExpressionType.GreaterThan, ExpressionType.GreaterThanOrEqual
		};

		internal static object[] Locals(object target)
			=> target == null ? null : (object[])Lua.ClosureLocalsFieldInfo.GetValue(target);

		internal static object[] Constants(object target)
			=> target == null ? null : (object[])constantsField.GetValue(target);

		internal static void Write(BinaryWriter writer, Delegate function)
		{
			var target = function.Target;
			if (target != null && target.GetType() != Lua.ClosureType)
				throw new NotSupportedException();

			var locals = Locals(target);
			if (locals != null && (locals.Length != 1 || locals[0] is not StrongBox<ModuleSlot<Assembly>>))
				throw new NotSupportedException();

			var constants = Constants(target);
			var count = constants?.Length ?? 0;
			if (count > MaxConstants)
				throw new NotSupportedException();

			writer.Write(locals != null);
			writer.Write(count);
			var indexes = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
			for (var i = 0; i < count; i++)
			{
				var value = constants[i];
				if (value == null)
					throw new NotSupportedException();
				if (!indexes.TryAdd(value, i))
				{
					writer.Write((byte)Recipe.Reference);
					writer.Write(indexes[value]);
				}
				else if (value is LuaExtensionRegistry)
					writer.Write((byte)Recipe.Extensions);
				else if (value is LuaInteger number)
				{
					writer.Write((byte)Recipe.Integer);
					writer.Write(number.Value);
				}
				else if (value is CallSite<Func<CallSite, object, bool>> truth &&
					truth.Binder is Lua.LuaConvertBinder convert && convert.Type == typeof(bool) && convert.Module == null)
					writer.Write((byte)Recipe.Truth);
				else if (locals != null && value is CallSite<Func<CallSite, object, Assembly, object>> one &&
					one.Binder is LuaModuleBinder { Binder: Lua.LuaUnaryOperationBinder op } && op.Module == null)
					WriteOperator(writer, Recipe.Unary, unary, op.Operation);
				else if (locals != null && value is CallSite<Func<CallSite, object, object, Assembly, object>> two &&
					two.Binder is LuaModuleBinder { Binder: Lua.LuaBinaryOperationBinder b } && b.Module == null &&
					(!b.IsInteger || b.Operation == ExpressionType.Divide))
					WriteOperator(writer, Recipe.Binary, binary, b.IsInteger ? Lua.IntegerDivide : b.Operation);
				else
					throw new NotSupportedException();
			}
		}

		private static void WriteOperator(BinaryWriter writer, Recipe recipe, ExpressionType[] operations, ExpressionType op)
		{
			var index = Array.IndexOf(operations, op);
			if (index < 0)
				throw new NotSupportedException();
			writer.Write((byte)recipe);
			writer.Write((byte)index);
		}

		internal static object Read(BinaryReader reader, Lua lua, Assembly module)
		{
			var locals = reader.ReadByte() switch
			{
				0 => null,
				1 => new object[] { new StrongBox<ModuleSlot<Assembly>>(new ModuleSlot<Assembly>(module)) },
				_ => throw new InvalidDataException()
			};
			var count = reader.ReadInt32();
			if ((uint)count > MaxConstants)
				throw new InvalidDataException();

			var constants = new object[count];
			for (var i = 0; i < count; i++)
			{
				switch ((Recipe)reader.ReadByte())
				{
					case Recipe.Reference:
						var index = reader.ReadInt32();
						if ((uint)index >= i)
							throw new InvalidDataException();
						constants[i] = constants[index];
						break;
					case Recipe.Extensions:
						constants[i] = lua.Extensions;
						break;
					case Recipe.Integer:
						constants[i] = new LuaInteger(reader.ReadInt64());
						break;
					case Recipe.Truth:
						constants[i] = CallSite<Func<CallSite, object, bool>>.Create(new Lua.LuaConvertBinder(lua, typeof(bool)));
						break;
					case Recipe.Unary when locals != null:
						var one = new Lua.LuaUnaryOperationBinder(lua, ReadOperator(reader, unary));
						constants[i] = CallSite<Func<CallSite, object, Assembly, object>>.Create(new LuaModuleBinder(one));
						break;
					case Recipe.Binary when locals != null:
						var op = ReadOperator(reader, binary);
						var integer = op == Lua.IntegerDivide;
						var two = new Lua.LuaBinaryOperationBinder(lua, integer ? ExpressionType.Divide : op, integer);
						constants[i] = CallSite<Func<CallSite, object, object, Assembly, object>>.Create(new LuaModuleBinder(two));
						break;
					default:
						throw new InvalidDataException();
				}
			}
			return Activator.CreateInstance(Lua.ClosureType, new object[] { constants, locals });
		}

		private static ExpressionType ReadOperator(BinaryReader reader, ExpressionType[] operations)
		{
			var index = reader.ReadByte();
			return index < operations.Length ? operations[index] : throw new InvalidDataException();
		}
	}
}
