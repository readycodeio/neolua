using System;
using System.Collections.Generic;
using System.IO;
using System.Linq.Expressions;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Neo.IronLua
{
	// Keep compiler-owned captures distinct from mutable Lua upvalues.
	internal readonly struct ModuleSlot<T>
	{
		public readonly T Value;
		public ModuleSlot(T value) => Value = value;
	}

	// A script has assembly access, but no declaring type or derived class.
	internal sealed class LuaMemberAccess
	{
		private readonly Func<Assembly, bool> hasInternals;
		private static readonly ConditionalWeakTable<Assembly, ConditionalWeakTable<Assembly, LuaMemberAccess>> grants = new();
		private static readonly LuaMemberAccess none = new(_ => false);
		internal static readonly LuaMemberAccess All = new(_ => true);

		// Nested dynamic conversions must use the same caller as the enclosing bind.
		private readonly Assembly caller;
		private readonly Func<Expression> getModule;
		internal Expression Module => caller != null ? Expression.Constant(caller, typeof(Assembly)) : getModule?.Invoke();

		private LuaMemberAccess(Assembly caller) => this.caller = caller;

		private LuaMemberAccess(Func<Assembly, bool> hasInternals, Func<Expression> getModule = null)
		{
			this.hasInternals = hasInternals;
			this.getModule = getModule;
		}

		private static readonly ConditionalWeakTable<Assembly, LuaMemberAccess> callers = new();

		public static implicit operator LuaMemberAccess(Assembly module)
			=> module == null ? null : callers.GetOrAdd(module, static caller => new LuaMemberAccess(caller));

		// One module can be an owner, a named friend (possibly with a specific key),
		// or neither. An unkeyed friend also represents keys with no more specific
		// grant. Probe just these cases as binding encounters new owners.
		internal static Expression Bind(Func<Assembly, Expression> test, Func<LuaMemberAccess, Expression> bind, Func<Expression> getModule = null)
		{
			if (test == null)
				return bind(null);

			Dictionary<Assembly, AssemblyName[]> owners = null;
			Queue<(Assembly Module, AssemblyName Identity)> pending = null;
			var root = new Decision();
			(Assembly Module, AssemblyName Identity) candidate = default;
			do
			{
				var node = root;
				Dictionary<Assembly, bool> answers = null;
				bool Check(Assembly owner)
				{
					answers ??= new(ReferenceEqualityComparer.Instance);
					if (answers.TryGetValue(owner, out var granted))
						return granted;

					owners ??= new(ReferenceEqualityComparer.Instance);
					if (!owners.TryGetValue(owner, out var friends))
					{
						friends = Friends(owner).ToArray();
						owners.Add(owner, friends);
						pending ??= new();
						pending.Enqueue((owner, owner.GetName()));
						foreach (var friend in friends)
							pending.Enqueue((null, friend));
					}
					granted = ReferenceEquals(owner, candidate.Module) || IsFriend(friends, candidate.Identity);
					answers.Add(owner, granted);
					node = node.Next(owner, granted);
					return granted;
				}

				// Follow previous answers first. Only a new path needs another bind.
				while (node.Owner != null)
					Check(node.Owner);
				if (node.Body != null)
					continue;

				try
				{
					var body = bind(new LuaMemberAccess(Check, getModule));
					node.Body = body;
				}
				catch (LuaEmitException e) when (owners != null)
				{
					node.Body = Lua.ThrowExpression(e.Message);
				}
			} while (pending != null && pending.TryDequeue(out candidate));

			return root.Emit(test);
		}

		private sealed class Decision
		{
			internal Assembly Owner;
			internal Expression Body;
			private Decision granted;
			private Decision denied;

			internal Decision Next(Assembly owner, bool allowed)
			{
				Owner = owner;
				return allowed ? granted ??= new() : denied ??= new();
			}

			internal Expression Emit(Func<Assembly, Expression> test)
			{
				// A check with only one possible answer needs no runtime branch.
				var node = this;
				while (node.Owner != null && (node.granted == null || node.denied == null))
					node = node.granted ?? node.denied;
				if (node.Owner == null)
					return node.Body;

				var yes = node.granted.Emit(test);
				var no = node.denied.Emit(test);
				if (yes.Type != no.Type)
				{
					if (no is UnaryExpression { NodeType: ExpressionType.Throw } error)
						no = Expression.Throw(error.Operand, yes.Type);
					else if (yes is UnaryExpression { NodeType: ExpressionType.Throw } failure)
						yes = Expression.Throw(failure.Operand, no.Type);
					else
					{
						yes = Lua.EnsureType(yes, typeof(object));
						no = Lua.EnsureType(no, typeof(object));
					}
				}
				return Expression.Condition(test(node.Owner), yes, no);
			}
		}

		private static bool Allowed(Assembly owner, LuaMemberAccess module)
			=> module != null && (module.caller != null ? HasInternals(owner, module.caller) : module.hasInternals(owner));

		internal static bool CanAccess(MemberInfo member, LuaMemberAccess module)
		{
			if (member is Type type)
				return CanAccess(type, module);
			if (member?.DeclaringType == null || !CanAccess(member.DeclaringType, module))
				return false;

			return member switch
			{
				MethodBase m => m.IsPublic || (m.IsAssembly || m.IsFamilyOrAssembly) && Allowed(m.DeclaringType.Assembly, module),
				FieldInfo f => f.IsPublic || (f.IsAssembly || f.IsFamilyOrAssembly) && Allowed(f.DeclaringType.Assembly, module),
				PropertyInfo p => CanAccess(p.GetMethod, module) || CanAccess(p.SetMethod, module),
				EventInfo e => CanAccess(e.AddMethod, module),
				_ => false
			};
		}

		internal static bool CanAccess(Type type, LuaMemberAccess module)
		{
			if (type == null)
				return false;
			if (type.IsVisible)
				return true;
			if (module == null)
				return false;
			if (type.HasElementType)
				return CanAccess(type.GetElementType(), module);
			if (type.IsConstructedGenericType)
				foreach (var argument in type.GetGenericArguments())
					if (!CanAccess(argument, module))
						return false;
			for (; type != null; type = type.DeclaringType)
			{
				if (type.IsPublic || type.IsNestedPublic)
					continue;
				if (!(type.IsNotPublic || type.IsNestedAssembly || type.IsNestedFamORAssem) ||
					!Allowed(type.Assembly, module))
					return false;
			}
			return true;
		}

		internal static bool HasInternals(Assembly owner, Assembly module)
		{
			if (module == null)
				return false;
			if (ReferenceEquals(owner, module))
				return true;

			return grants.GetOrCreateValue(owner).GetOrAdd(module,
				static (caller, declaring) => IsFriend(Friends(declaring), caller.GetName()) ? All : none, owner) == All;
		}

		private static bool IsFriend(IEnumerable<AssemblyName> friends, AssemblyName identity)
		{
			if (identity == null)
				return false;

			foreach (var friend in friends)
			{
				if (!String.Equals(friend.Name, identity.Name, StringComparison.OrdinalIgnoreCase))
					continue;
				var key = friend.GetPublicKey();
				if (key is not { Length: > 0 } || identity.GetPublicKey() is byte[] actual && key.SequenceEqual(actual))
					return true;
			}
			return false;
		}

		private static IEnumerable<AssemblyName> Friends(Assembly owner)
		{
			foreach (var grant in owner.GetCustomAttributes<InternalsVisibleToAttribute>())
			{
				AssemblyName friend;
				try
				{
					friend = new AssemblyName(grant.AssemblyName);
				}
				catch (Exception ex) when (ex is FileLoadException or ArgumentException)
				{
					// Malformed metadata cannot grant access. Check any other grants.
					continue;
				}

				if (friend.Version != null || friend.CultureName != null)
					continue;

				if (friend.GetPublicKey() is { Length: > 0 } ||
					friend.GetPublicKeyToken() == null && owner.GetName().GetPublicKey() is not { Length: > 0 })
					yield return friend;
			}
		}
	}
}
