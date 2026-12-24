using System;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class ModuleAccessTests
	{
		private static Type HiddenType(string owner, params string[] friends)
		{
			var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(owner), AssemblyBuilderAccess.RunAndCollect);
			foreach (var friend in friends)
				assembly.SetCustomAttribute(new CustomAttributeBuilder(
					typeof(InternalsVisibleToAttribute).GetConstructor(new[] { typeof(string) }), new object[] { friend }));
			return assembly.DefineDynamicModule(owner).DefineType("Hidden", TypeAttributes.NotPublic).CreateType();
		}

		private static Func<Assembly, int> BindAccess(Type[] types, out int attempts)
		{
			var module = Expression.Parameter(typeof(Assembly));
			int count = 0;
			var body = LuaMemberAccess.Bind(owner => Expression.Call(typeof(LuaMemberAccess),
				nameof(LuaMemberAccess.HasInternals), null, Expression.Constant(owner, typeof(Assembly)), module), access =>
			{
				count++;
				int mask = 0;
				for (int i = 0; i < types.Length; i++)
					if (LuaMemberAccess.CanAccess(types[i], access))
						mask |= 1 << i;
				return Expression.Constant(mask);
			});
			attempts = count;
			return Expression.Lambda<Func<Assembly, int>>(body, module).Compile();
		}

		[TestMethod]
		public void IndependentOwnersNeedOnlyLinearBindingAttempts()
		{
			var types = Enumerable.Range(0, 10).Select(i => HiddenType("Owner" + i)).ToArray();
			var visible = BindAccess(types, out var attempts);
			Assert.IsTrue(attempts <= 2 * types.Length + 1, $"Binding took {attempts} attempts");
			Assert.AreEqual(0, visible(null));
			Assert.AreEqual(0, visible(HiddenType("Owner0").Assembly));
			for (int i = 0; i < types.Length; i++)
				Assert.AreEqual(1 << i, visible(types[i].Assembly));
		}

		[TestMethod]
		public void EquivalentFriendsShareTheSameBinding()
		{
			var names = Enumerable.Range(0, 40).Select(i => "Friend" + i).ToArray();
			var owner = HiddenType("Shared", names);
			var visible = BindAccess(new[] { owner }, out var attempts);
			Assert.IsTrue(attempts <= 2, $"Binding took {attempts} attempts");
			Assert.AreEqual(1, visible(HiddenType("Friend39").Assembly));
			Assert.AreEqual(0, visible(HiddenType("Other").Assembly));
		}

		[TestMethod]
		public void SharedFriendsCanSeeDifferentSubsetsByKeyAndOwner()
		{
			const string name = "ModuleAccessSignedCaller";
			var caller = new AssemblyName(name);
			caller.SetPublicKey(typeof(ModuleAccessTests).Assembly.GetName().GetPublicKey());
			var module = AssemblyBuilder.DefineDynamicAssembly(caller, AssemblyBuilderAccess.RunAndCollect);
			var key = Convert.ToHexString(caller.GetPublicKey());
			var types = new[]
			{
				HiddenType("First", name, "Second"),
				HiddenType("Second", $"{name}, PublicKey={key}"),
				HiddenType(name)
			};
			var visible = BindAccess(types, out _);
			Assert.AreEqual(3, visible(module));
			Assert.AreEqual(3, visible(types[1].Assembly));
			Assert.AreEqual(5, visible(types[2].Assembly));
			Assert.AreEqual(1, visible(HiddenType(name).Assembly));
			Assert.AreEqual(0, visible(null));
		}
	}
}
