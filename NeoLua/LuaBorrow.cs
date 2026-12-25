using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Neo.IronLua
{
	// A slot lives only in the compiled frame. Tag is either an ordinary Lua
	// value or an interned description, never an address or an owner handle.
	// The DLR sees only Tag. Only the typed plan receives the slot itself.
	internal readonly ref struct LuaBorrow
	{
		internal delegate object BoxLocation(LuaBorrow slot);

		internal sealed class Shape
		{
			internal readonly Type Type;
			internal readonly bool Writable;
			internal readonly int ScopeDepth;
			internal readonly BoxLocation Export;
			internal Shape(Type type, bool writable, int scopeDepth = 0, BoxLocation export = null)
				=> (Type, Writable, ScopeDepth, Export) = (type, writable, scopeDepth, export);
		}

		private static class Shapes<T>
		{
			private static BoxLocation Bind(string method)
				=> typeof(LuaBorrow).GetMethod(method, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
					.MakeGenericMethod(typeof(T)).CreateDelegate<BoxLocation>();

			internal static readonly Shape Readonly = new(typeof(T), false, export:
				typeof(IBoxable).IsAssignableFrom(typeof(T)) ? Bind(nameof(ExportLocation)) : null);
			internal static readonly Shape Mutable = new(typeof(T), true, export:
				typeof(IBoxableMutable).IsAssignableFrom(typeof(T)) ? Bind(nameof(ExportMutableLocation)) : Readonly.Export);
		}

		// Exactly one GC-tracked interior reference. The byte is an erased
		// type only. No indexing, byte loads, address arithmetic or pinning.
		private readonly Span<byte> address;
		internal readonly object Tag;
		private bool Live => Tag is Shape;
		internal const string Escape = "Cannot box, store or return a scoped borrow.";

		private LuaBorrow(object tag, Span<byte> address)
		{
			Tag = tag;
			this.address = address;
		}

		internal static LuaBorrow Value(object value)
			=> value is Shape ? throw new InvalidOperationException() : new LuaBorrow(value, default);

		// A continuation's token names a typed parameter. It holds neither
		// the view nor an address and cannot be dereferenced by Address<T>.
		internal static LuaBorrow Native(Shape token)
			=> token.Type.IsByRefLike && !token.Writable
				? new LuaBorrow(token, default) : throw new InvalidOperationException();

		internal static LuaBorrow Location<T>(ref T location, bool writable)
		{
			if (!LuaStruct.IsStruct(typeof(T)) || Unsafe.IsNullRef(ref location))
				throw new LuaRuntimeException("Invalid managed reference.", null);
			return new LuaBorrow(writable ? Shapes<T>.Mutable : Shapes<T>.Readonly,
				MemoryMarshal.CreateSpan(ref Unsafe.As<T, byte>(ref location), 1));
		}

		// Never expose this to scripts. The plan requests write permission
		// before any potentially mutating use, including a non-readonly call.
		internal static ref T Address<T>(LuaBorrow slot, bool write)
		{
			if (slot.Tag is not Shape shape || shape.Type != typeof(T) || slot.address.IsEmpty)
				throw new InvalidOperationException("Mismatched managed reference.");
			if (write && !shape.Writable)
				throw new LuaRuntimeException($"Cannot edit an immutable {typeof(T).Name}.", null);
			return ref Unsafe.As<byte, T>(ref MemoryMarshal.GetReference(slot.address));
		}

		internal static T Read<T>(LuaBorrow slot) => Address<T>(slot, false);
		internal static void Replace<T>(LuaBorrow slot, T value) => Address<T>(slot, true) = value;

		internal static bool Same(LuaBorrow a, LuaBorrow b)
			=> a.Tag is Shape left && b.Tag is Shape right && left.Type == right.Type
				&& Unsafe.AreSame(ref MemoryMarshal.GetReference(a.address), ref MemoryMarshal.GetReference(b.address));

		private static object ExportLocation<T>(LuaBorrow slot) where T : struct, IBoxable
			=> LuaStruct.RequireBox(((Shape)slot.Tag).Writable ? Address<T>(slot, true).Box() : Read<T>(slot).Box(), false);

		private static object ExportMutableLocation<T>(LuaBorrow slot) where T : struct, IBoxableMutable
			=> LuaStruct.RequireBox(Address<T>(slot, true).BoxMutable(), true);

		internal static object Export(LuaBorrow slot)
		{
			if (slot.Tag is not Shape { Export: BoxLocation box })
				return LuaStruct.Export(Object(slot));
			// A direct conversion can consume the location without ever
			// assigning it to a local that would guard its lifetime.
			LuaThread.EnterViewScope();
			try
			{
				return box(slot);
			}
			finally
			{
				LuaThread.LeaveViewScope();
			}
		}

		internal static object TableOperand(LuaBorrow slot)
			=> slot.Live ? LuaStruct.SingleBox(Export(slot)) : LuaStruct.TableOperand(slot.Tag);

		internal static object Object(LuaBorrow slot)
			=> slot.Live ? throw new LuaRuntimeException(slot.Tag is Shape shape && shape.Type.IsByRefLike
				? "Cannot box, store or return a scoped view." : Escape, null) : slot.Tag;
		internal static LuaResult Results(LuaBorrow slot) => (LuaResult)Object(slot);
		internal static LuaReference Reference(LuaBorrow slot) => (LuaReference)Object(slot);

		// A later binding may name an earlier view. Compare the lifetime
		// of the actual producer with that of the destination.
		internal static LuaBorrow Outer(LuaBorrow slot, int destination)
			=> slot.Tag is Shape shape && shape.Type.IsByRefLike && shape.ScopeDepth > destination
				? throw new LuaRuntimeException("Cannot store a scoped view in an outer local.", null) : slot;

		// Only native tokens constrain subsequent writes. Ordinary managed
		// locations can still replace ordinary Lua values and vice versa.
		private Type ViewType => Tag is Shape shape && shape.Type.IsByRefLike ? shape.Type : null;

		internal static string RebindError(string name, Type target, Type source)
			=> target?.IsByRefLike == true
				? $"Cannot assign a value of an incompatible type to variable '{name}', whose type is pinned to '{target.Name}'."
				: $"Cannot assign ref struct '{source.Name}' to variable '{name}' because it has an incompatible type.";

		// Copying a typed alias could detach a caller's reference. Even a
		// matching type cannot make that copy safe.
		internal static object RejectViewCopy(Type source, string name, LuaBorrow target)
			=> throw new LuaRuntimeException(RebindError(name, target.ViewType, source), null);

		internal static void CheckRebind(LuaBorrow target, LuaBorrow source, string name)
		{
			var current = target.ViewType;
			var incoming = source.ViewType;
			if (current != incoming)
				throw new LuaRuntimeException(RebindError(name, current, incoming), null);
		}

		internal static object Capture(LuaBorrow slot)
			=> slot.Live ? throw new LuaRuntimeException("Cannot capture a scoped borrow.", null) : slot.Tag;

		internal static void Assign(ref LuaBorrow target, LuaBorrow source)
		{
			if (source.Live != target.Live)
			{
				if (source.Live)
					LuaThread.EnterViewScope();
				else
					LuaThread.LeaveViewScope();
			}
			target = source;
		}
	}
}
