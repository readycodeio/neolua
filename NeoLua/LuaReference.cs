using System;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;

namespace Neo.IronLua
{
	// Shared by the local, its closures and all active CLR arguments. A pin
	// protects the field's type while a managed address exists, not its GC location.
	internal sealed class LuaReference
	{
		private LuaValue storage;
		private Type target;
		private object previous;

		public LuaReference(object value, Type declaredType, bool assignable)
		{
			DeclaredType = declaredType;
			Assignable = assignable;
			storage.Write(value);
		}

		internal Type DeclaredType { get; }
		internal bool Assignable { get; }
		internal Type StorageType => target ?? DeclaredType;
		internal bool IsPinned => storage.IsPinned;
		internal bool IsLuaInteger => storage.IsLuaInteger && !storage.IsPinned;

		internal bool MatchesSignature(Type storageType, Type bindingType, bool luaInteger)
			=> StorageType == storageType && BindingType == bindingType && IsLuaInteger == luaInteger;
		internal Type BindingType => target ?? (DeclaredType == typeof(object) ? storage.BindingType : DeclaredType);

		// A user struct can itself implement IStrongBox. Only unwrap the
		// reference-type holder we created for the duration of a borrow.
		private IStrongBox Holder => storage.IsPinned && storage.Box is not ValueType ? storage.Box as IStrongBox : null;

		public object Value
		{
			get => Holder is IStrongBox box ? box.Value : storage.Read();
			set
			{
				if (!storage.IsPinned)
					storage.Write(value);
				else if (Holder is IStrongBox box)
					box.Value = ReferenceValue(value, target);
				else if (LuaValue.IsScalar(target))
					storage.Write(ScalarValue(value, target), true, storage.IsLuaInteger);
				else if (!ReferenceEquals(value, storage.Box))
					throw InvalidStorage(target);
			}
		}

		private LuaRuntimeException InvalidStorage(Type type)
			=> new LuaRuntimeException(storage.IsPinned
				? $"This variable is type-pinned to {target.Name} during a CLR call."
				: $"A ref {type.Name} argument requires compatible writable storage.", 1, true);

		private object ScalarValue(object value, Type type)
		{
			static bool Numeric(Type t) => !t.IsEnum && Type.GetTypeCode(t) is >= TypeCode.SByte and <= TypeCode.Decimal;

			if (value is LuaInteger integer)
				value = integer.Value;
			if (value?.GetType() == type)
				return value;
			if (value == null || !Numeric(value.GetType()) || !Numeric(type))
				throw InvalidStorage(type);
			try
			{
				// Reject rounding as well as overflow. In particular a Lua integer
				// must never pass through double on its way to a CLR integer field.
				var converted = Convert.ChangeType(value, type);
				if (value.Equals(Convert.ChangeType(converted, value.GetType())))
					return converted;
			}
			catch (OverflowException) { }
			throw InvalidStorage(type);
		}

		private object ReferenceValue(object value, Type type)
		{
			if (type == typeof(decimal))
				return ScalarValue(value, type);
			value = LuaInteger.ToClr(value);
			if (LuaStruct.IsSnapshot(value) || (value == null ? type.IsValueType : !type.IsInstanceOfType(value)))
				throw InvalidStorage(type);
			return value;
		}

		internal void WrapResult(ILuaMethodProvider provider)
		{
			// A ref borrow preserves scalar storage and writable struct aliases.
			if (DeclaredType == typeof(object) && !IsPinned && (Value is not ValueType || LuaStruct.IsSnapshot(Value)))
				Value = provider.Wrap(Value);
		}

		public bool Enter(Type elementType, bool isOut)
		{
			if ((!Assignable && (isOut || !LuaStruct.IsStruct(elementType))) ||
				(DeclaredType != typeof(object) && DeclaredType != elementType) ||
				Nullable.GetUnderlyingType(elementType) != null || elementType.IsByRefLike)
				throw InvalidStorage(elementType);
			if (storage.IsPinned)
			{
				if (target != elementType)
					throw InvalidStorage(elementType);
				return false;
			}

			var original = storage.Read();
			var value = isOut ? null : original;
			// A ref borrow must leave the value's type unchanged even for an
			// empty call. Only Lua integers can adapt to a checked CLR width.
			var luaInteger = value is LuaInteger;
			if (luaInteger)
			{
				if (elementType.IsEnum || Type.GetTypeCode(elementType) is < TypeCode.SByte or > TypeCode.UInt64)
					throw InvalidStorage(elementType);
				value = ScalarValue(value, elementType);
			}
			else if (!isOut && !elementType.IsInstanceOfType(value))
				throw InvalidStorage(elementType);

			if (LuaValue.IsScalar(elementType))
				storage.Write(isOut ? Activator.CreateInstance(elementType) : value, true, luaInteger);
			else if (LuaStruct.IsStruct(elementType))
			{
				// An out value replaces the binding, even when it held a snapshot.
				// Mark the fresh box before a callback can observe it.
				if (isOut)
					value = LuaStruct.MarkBox(RuntimeHelpers.GetUninitializedObject(elementType), elementType);
				else if (LuaStruct.IsSnapshot(value))
					throw new LuaRuntimeException($"A ref {elementType.Name} argument requires writable storage. Use clone(value) to edit a copy.", 1, true);
				storage.Write(value, true);
			}
			else
			{
				var box = (IStrongBox)Activator.CreateInstance(typeof(StrongBox<>).MakeGenericType(elementType));
				if (!isOut)
					box.Value = ReferenceValue(value, elementType);
				storage.Write(box, true);
			}
			previous = original;
			target = elementType;
			return true;
		}

		// Only argument setup can roll back a binding. Once the host has
		// started, its writes survive even an exceptional return.
		public void Abort(bool owner)
		{
			if (!owner)
				return;
			storage.Write(previous);
			previous = null;
			target = null;
		}

		public void Exit(bool owner)
		{
			if (!owner)
				return;
			if (Holder is IStrongBox box)
				storage.Write(box.Value);
			else
				storage.Release();
			previous = null;
			target = null;
		}

		internal static Expression Address(Expression slot, Type elementType)
		{
			var storage = Expression.Field(slot, nameof(LuaReference.storage));
			if (LuaValue.IsScalar(elementType))
				return LuaValue.ScalarAddress(storage, elementType);
			var box = Expression.Field(storage, nameof(LuaValue.Box));
			// IL unbox keeps aliases on the original box. Replacing the whole struct via
			// this controlled-mutability pointer works in .NET 10 Release but is unsupported
			// (see Unsafe.Unbox<T>). If StructRefTests.BothArgumentsAliasDuringWholeValueReplacement
			// regresses, revisit StrongBox<T>.Value and its effect on CLR object identity.
			if (LuaStruct.IsStruct(elementType))
				return Expression.Unbox(box, elementType);
			return Expression.Field(Expression.Convert(box, typeof(StrongBox<>).MakeGenericType(elementType)), nameof(StrongBox<object>.Value));
		}
	}
}
