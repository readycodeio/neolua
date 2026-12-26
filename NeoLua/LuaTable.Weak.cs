using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Neo.IronLua
{
	public partial class LuaTable
	{
		// Share the existing spare-cursor field. Ordinary tables need no extra
		// fields or allocations for weak entries and metatable bookkeeping.
		private sealed class TableReferences
		{
			internal Stack<WeakReference<object>> SpareCursors;
			internal WeakStorage Weak;
			internal Lua.TableFinalizer Finalizer;
			private List<WeakReference<LuaTable>> users;
			private int cursor;

			// A shared class metatable can see many short-lived instances. Reuse
			// dead handles without scanning the whole class on every allocation.
			// Long handles keep resurrected instances subscribed to mode changes.
			internal void Attach(LuaTable user)
			{
				users ??= new List<WeakReference<LuaTable>>(1);
				for (var attempt = 0; attempt < 2 && attempt < users.Count; attempt++)
				{
					var slot = users[cursor];
					cursor = cursor + 1 == users.Count ? 0 : cursor + 1;
					if (!slot.TryGetTarget(out _))
					{
						slot.SetTarget(user);
						return;
					}
				}
				users.Add(new WeakReference<LuaTable>(user, trackResurrection: true));
			}

			internal void Detach(LuaTable user)
			{
				for (int i = 0; i < users.Count; i++)
				{
					if (users[i].TryGetTarget(out var target) && ReferenceEquals(target, user))
					{
						users[i].SetTarget(null);
						cursor = i;
						break;
					}
				}
			}

			internal void RefreshUsers()
			{
				if (users == null)
					return;
				foreach (var weak in users)
					if (weak.TryGetTarget(out var user))
						user.UpdateWeakMode();
			}
		}

		private TableReferences references;
		private TableReferences References => references ??= new TableReferences();
		private WeakStorage Weak => references?.Weak;

		// Distinguish internal handles from a host's own WeakReference userdata.
		private sealed class WeakSlot : WeakReference
		{
			internal WeakSlot(object value, bool trackResurrection = false) : base(value, trackResurrection) { }
		}

		private static object ReadSlot(object slot)
			=> slot is WeakSlot weak ? weak.Target : slot;

		private sealed class WeakStorage
		{
			internal readonly bool Keys, Values;
			internal int Collection = GC.CollectionCount(0);
			private ConditionalWeakTable<object, object> dependents;

			internal WeakStorage(bool keys, bool values)
			{
				Keys = keys;
				Values = values;
			}

			// Strings and numeric/boolean values survive even if their CLR
			// representation happens to be a heap object.
			private static bool Collectible(object item)
				=> item != null && item is not (string or ValueType);

			internal object StoreValue(object value)
				=> Values && Collectible(value) ? new WeakSlot(value) : value;

			internal void Store(ref LuaTableEntry entry, object key, object value)
			{
				if (Keys && Collectible(key))
				{
					// A finalized table can still identify its entry during __gc.
					entry.keyOrCursor = new WeakSlot(key, trackResurrection: true);
					if (!Values && Collectible(value))
					{
						// Only the dependent handle roots the value. Even an
						// indirect reference from value back to key cannot keep
						// an otherwise unreachable cycle alive.
						(dependents ??= new()).AddOrUpdate(key, value);
						entry.value = new WeakSlot(value, trackResurrection: true);
						return;
					}
					dependents?.Remove(key);
				}
				else
					entry.keyOrCursor = key;
				entry.value = StoreValue(value);
			}

			internal void Forget(object key)
			{
				if (key != null)
					dependents?.Remove(key);
			}
		}

		// A metatable may acquire or lose __mode after attachment. Keep its
		// users weak, including when many instances share one class metatable.
		private void SetWeakMetatable(LuaTable value, Lua engine)
		{
			if (!ReferenceEquals(metaTable, value))
			{
				metaTable?.references?.Detach(this);
				metaTable = value;
				value?.References.Attach(this);
				UpdateWeakMode(engine);
			}
		}

		private void RefreshUsers()
			=> references?.RefreshUsers();

		private void UpdateWeakMode(Lua engine = null)
		{
			// Lua 5.4's traversetable only scans short strings and stops at NUL.
			var mode = metaTable?.GetMemberValueCore("__mode", rawGet: true) as string;
			var flags = mode != null && LuaString.Length(mode) <= 40 ? mode.AsSpan() : default;
			var end = flags.IndexOf('\0');
			if (end >= 0)
				flags = flags[..end];
			var keys = flags.Contains('k');
			var values = flags.Contains('v');
			var old = Weak;
			if (keys == (old?.Keys ?? false) && values == (old?.Values ?? false))
				return;

			SweepWeak();
			var storage = keys || values ? new WeakStorage(keys, values) : null;
			if (values != (old?.Values ?? false))
			{
				for (var i = 0; i < arrayList.Length; i++)
					arrayList[i] = values ? storage.StoreValue(arrayList[i]) : ReadSlot(arrayList[i]);
			}
			for (var i = classDefinition.Count; i < entries.Length; i++)
			{
				ref var entry = ref entries[i];
				if (!entry.IsLive)
					continue;
				var key = entry.key;
				var value = entry.Value;
				if (key == null || value == null)
					RemoveCollected(i);
				else if (storage == null)
				{
					entry.keyOrCursor = key;
					entry.value = value;
				}
				else
					storage.Store(ref entry, key, value);
			}
			References.Weak = storage;
			if (values && !keys)
				(engine ?? Lua.DumpScope.Current?.Lua)?.TrackWeakValues(this);
		}

		internal void SweepWeak()
		{
			if (Weak is WeakStorage storage && storage.Collection != GC.CollectionCount(0))
				SweepWeak(storage);
		}

		// Sweep lazily once per collection on the table's owning thread.
		// Deletion retains the usual next cursor and never calls Lua hooks.
		private void SweepWeak(WeakStorage storage)
		{
			storage.Collection = GC.CollectionCount(0);
			if (storage.Values)
			{
				for (var i = 0; i < arrayList.Length; i++)
				{
					if (arrayList[i] is WeakSlot weak && weak.Target == null)
					{
						arrayList[i] = null;
						arrayLength = Math.Min(arrayLength, i);
						count--;
						version++;
					}
				}
			}
			for (var i = classDefinition.Count; i < entries.Length; i++)
			{
				ref var entry = ref entries[i];
				if (entry.IsLive && (entry.key == null || entry.Value == null))
					RemoveCollected(i);
			}
		}

		private void RemoveCollected(int index)
		{
			if (entries[index].keyOrCursor is string)
				memberCount--;
			RemoveValue(index);
		}

		private object StoreValue(object value)
			=> Weak is WeakStorage storage ? storage.StoreValue(value) : value;

		private int LiveCount { get { SweepWeak(); return count; } }
		private int LiveMembers { get { SweepWeak(); return memberCount; } }
	}
}
