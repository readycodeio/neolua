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
			private WeakReference<LuaTable> singleUser;
			private ConditionalWeakTable<LuaTable, object> sharedUsers;

			// A one-off metatable only needs one weak handle. Upgrade to an
			// identity map when a second table uses the same metatable.
			internal void Attach(LuaTable user)
			{
				if (sharedUsers == null)
				{
					if (singleUser == null)
					{
						singleUser = new(user);
						return;
					}
					if (!singleUser.TryGetTarget(out var first))
					{
						singleUser.SetTarget(user);
						return;
					}
					sharedUsers = new();
					sharedUsers.Add(first, null);
					singleUser = null;
				}
				sharedUsers.Add(user, null);
			}

			internal void Detach(LuaTable user)
			{
				if (sharedUsers != null)
					sharedUsers.Remove(user);
				else
					singleUser?.SetTarget(null);
			}

			internal void RefreshUsers()
			{
				if (sharedUsers != null)
				{
					foreach (var pair in sharedUsers)
						pair.Key.UpdateWeakMode();
				}
				else if (singleUser != null && singleUser.TryGetTarget(out var user))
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
		private void SetMetaTable(LuaTable value)
		{
			if (!ReferenceEquals(metaTable, value))
			{
				metaTable?.references?.Detach(this);
				metaTable = value;
				value?.References.Attach(this);
				UpdateWeakMode();
			}
		}

		private void RefreshUsers()
			=> references?.RefreshUsers();

		private void UpdateWeakMode()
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
		}

		private void SweepWeak()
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
