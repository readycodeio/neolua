using System.Collections.Generic;
using System.Dynamic;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	public static class CacheProbeExtensions
	{
		public static string DescribeSequence<T>(this IEnumerable<T> items, object tag)
			=> $"public {typeof(T).Name} {items.First()} {tag}";

		internal static string DescribeSequence<T>(this IEnumerable<T> items, string tag)
			=> $"internal {typeof(T).Name} {items.First()} {tag}";
	}

	[TestClass]
	public class GenericExtensionCacheTests
	{
		// Count entry into the DLR binder without changing its overload selection.
		public sealed class ObservedList<T> : List<T>, IDynamicMetaObjectProvider
		{
			public int BindCount { get; private set; }

			DynamicMetaObject IDynamicMetaObjectProvider.GetMetaObject(Expression parameter)
				=> new Observer(parameter, this);

			private sealed class Observer(Expression expression, ObservedList<T> items)
				: DynamicMetaObject(expression, BindingRestrictions.Empty, items)
			{
				public override DynamicMetaObject BindInvokeMember(InvokeMemberBinder binder, DynamicMetaObject[] args)
				{
					items.BindCount++;
					return base.BindInvokeMember(binder, args);
				}
			}
		}

		[TestInitialize]
		public void RegisterExtensions() => LuaType.RegisterTypeExtension(typeof(CacheProbeExtensions));

		[TestMethod]
		public void ReuseTheRuleAcrossValuesButDistinguishReceiverArgumentAndModule()
		{
			using var lua = new Lua();
			var chunk = lua.CompileChunk("""
				local result
				for i = 1, 100 do
					result = items:DescribeSequence(tag)
				end
				return result
				""", "cache.lua", null);
			var owner = lua.CreateEnvironment(typeof(CacheProbeExtensions).Assembly);
			var other = lua.CreateEnvironment();

			void Check<T>(LuaGlobal env, T first, object tag, string expected, int binds)
			{
				var items = new ObservedList<T> { first };
				env["items"] = items;
				env["tag"] = tag;
				Assert.AreEqual(expected, chunk.Run(env)[0]);
				Assert.AreEqual(binds, items.BindCount);
			}

			Check(owner, 1, "a", "internal Int32 1 a", 1);
			Check(owner, 2, "b", "internal Int32 2 b", 0);
			Check(owner, 3, 42, "public Int32 3 42", 1);
			Check(owner, "x", "c", "internal String x c", 1);
			Check(other, 4, "d", "public Int32 4 d", 1);
			Check(owner, 5, "e", "internal Int32 5 e", 0);
		}

		private sealed class DirectCallVisitor : ExpressionVisitor
		{
			public bool Found { get; private set; }

			protected override Expression VisitMethodCall(MethodCallExpression node)
			{
				if (node.Method.DeclaringType == typeof(CacheProbeExtensions) &&
					node.Method.Name == nameof(CacheProbeExtensions.DescribeSequence) &&
					node.Method.GetGenericArguments().Single() == typeof(int))
					Found = true;
				return base.VisitMethodCall(node);
			}
		}

		[TestMethod]
		public void TypedReceiverCompilesToAClosedExtensionCall()
		{
			using var lua = new Lua();
			using var lexer = LuaLexer.Create("typed.lua", new StringReader("""
				local items : int[] = host
				return items:DescribeSequence("tag")
				"""));
			var tree = Neo.IronLua.Parser.ParseChunk(lua, new LuaCompileOptions(), true, lexer, null, typeof(LuaResult), null);
			var calls = new DirectCallVisitor();
			calls.Visit(tree);
			Assert.IsTrue(calls.Found);
		}
	}
}
