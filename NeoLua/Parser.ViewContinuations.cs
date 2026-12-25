using System;
using System.Collections.Generic;
using System.Dynamic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Neo.IronLua
{
	internal static partial class Parser
	{
		internal static Expression ProtectView(Expression body)
			=> new ViewBindings(new HashSet<Expression>()).Visit(body);

		// A dynamically selected CLR producer can have a byref-like return.
		// Neither the DLR nor a boxed local can carry it. Mark the boundaries
		// where a typed continuation can take over, without changing evaluation
		// order on the ordinary path. These nodes disappear before compilation.
		private sealed class ViewRegion : Expression
		{
			internal readonly Expression Body;
			internal readonly bool Operation;
			internal readonly Type Requested;
			internal ViewRegion(Expression body, bool operation = false, Type requested = null)
				=> (Body, Operation, Requested) = (body, operation, requested);

			public override ExpressionType NodeType => ExpressionType.Extension;
			public override Type Type => Requested ?? Body.Type;

			protected override Expression VisitChildren(ExpressionVisitor visitor)
				=> new ViewRegion(visitor.Visit(Body), Operation, Requested);
		}

		private sealed class ViewAccess : Expression
		{
			internal readonly Lua Runtime;
			internal readonly CallSiteBinder Binder;
			internal readonly LuaModuleBinder Wrapper;
			internal readonly Type[] Types;
			internal readonly Expression[] Descriptors, Operands;
			internal readonly Expression Fallback, Enabled;

			internal ViewAccess(Lua runtime, CallSiteBinder binder, LuaModuleBinder wrapper, Type[] types,
				Expression[] descriptors, Expression[] operands, Expression fallback, Expression enabled)
			{
				Runtime = runtime;
				Binder = binder;
				Wrapper = wrapper;
				Types = types;
				Descriptors = descriptors;
				Operands = operands;
				Fallback = fallback;
				Enabled = enabled;
			}

			public override ExpressionType NodeType => ExpressionType.Extension;
			public override Type Type => typeof(LuaBorrow);
			protected override Expression VisitChildren(ExpressionVisitor visitor)
				=> new ViewAccess(Runtime, Binder, Wrapper, Types, Descriptors.Select(visitor.Visit).ToArray(),
					Operands.Select(visitor.Visit).ToArray(), visitor.Visit(Fallback), visitor.Visit(Enabled));
		}

		// Stack slots carry only a unique per-site token for a native binding.
		// All actual values are typed locals or synchronous delegate inputs.
		private sealed class ViewCompiler : DynamicExpressionVisitor
		{
			private readonly LuaBorrow.Shape[] tokens;
			private readonly ParameterExpression[] views;
			private readonly Stack<Expression> path = new();
			private readonly Stack<(ViewRegion Region, LabelTarget Exit)> regions = new();
			private readonly HashSet<LabelTarget> used = new();

			internal ViewCompiler(LuaBorrow.Shape[] tokens = null, ParameterExpression[] views = null)
			{
				this.tokens = tokens ?? Array.Empty<LuaBorrow.Shape>();
				this.views = views ?? Array.Empty<ParameterExpression>();
			}

			public override Expression Visit(Expression node)
			{
				path.Push(node);
				var result = base.Visit(node);
				path.Pop();
				return result;
			}

			protected override Expression VisitLambda<T>(Expression<T> node)
				=> node.Update(new ViewCompiler().Visit(node.Body), node.Parameters);

			protected override Expression VisitExtension(Expression node)
			{
				if (node is ViewRegion region)
				{
					var exit = Expression.Label(region.Type);
					regions.Push((region, exit));
					var body = Visit(region.Body);
					regions.Pop();
					if (region.Requested != null)
					{
						var slot = Expression.Variable(typeof(LuaBorrow));
						Expression result = Lua.ThrowExpression("A scoped view requires a matching typed value.", region.Type);
						for (int i = 0; i < views.Length; i++)
							if (views[i].Type == region.Type)
								result = Expression.Condition(Expression.ReferenceEqual(Expression.Field(slot, nameof(LuaBorrow.Tag)),
									Expression.Constant(tokens[i])), views[i], result);
						body = Expression.Block(new[] { slot }, Expression.Assign(slot, body), result);
					}
					if (!used.Contains(exit))
						return body;
					if (exit.Type == typeof(void))
						return Expression.Block(body, Expression.Label(exit));
					var output = Expression.Variable(exit.Type);
					return Expression.Block(new[] { output }, Expression.Assign(output, body), Expression.Label(exit, output));
				}
				if (node is not ViewAccess access)
					return base.VisitExtension(node);

				// Skip this operation's own frame. Its consumer is the outer
				// operation, the typed destination, or the declaring Lua block.
				ViewContinuation continuation = null;
				LabelTarget target = null;
				if (access.Binder is GetMemberBinder or GetIndexBinder or InvokeMemberBinder or InvokeBinder && regions.Count > 1)
				{
					foreach (var (frame, exit) in regions.Skip(1))
					{
						var suffix = Remaining(path, frame);
						if (suffix == null)
							break;
						target = exit;
						continuation = new ViewContinuation(suffix, tokens, views);
						if (!frame.Operation)
							break;
					}
				}

				var selector = new LuaBorrowBinder(access.Runtime, access.Binder, access.Types,
					access.Wrapper?.Annotations, access.Wrapper?.Aliases, tokens, continuation);
				var plan = Expression.Variable(selector.ReturnType);
				Expression choose = Expression.Dynamic(selector, selector.ReturnType, access.Descriptors);
				if (access.Enabled != null)
					choose = Expression.Condition(access.Enabled, choose, Expression.Default(plan.Type));

				var operands = access.Operands.Concat(views).ToArray();
				Expression run = Expression.Condition(Expression.ReferenceEqual(plan, Expression.Default(plan.Type)),
					access.Fallback, Expression.Invoke(Lua.EnsureType(plan, selector.PlanType), operands));
				if (continuation != null)
				{
					used.Add(target);
					run = Expression.Condition(Expression.TypeIs(plan, typeof(NativePlan)),
						Expression.Return(target, continuation.Call(plan, operands), typeof(LuaBorrow)), run);
				}
				return Expression.Block(new[] { plan }, Expression.Assign(plan, choose), run);
			}

			// Walking from the completed operation back to its consumer gives
			// the continuation. Omit completed statements, tests and operands.
			// Finally handlers above the split unwind on the original stack.
			private static Expression Remaining(IEnumerable<Expression> path, ViewRegion frame)
			{
				Expression child = null;
				bool producer = true;
				Expression result = ViewContinuation.Input;
				foreach (var parent in path)
				{
					if (parent == frame)
						return new ViewRegion(result, frame.Operation, frame.Requested);
					if (child != null)
					{
						switch (parent)
						{
							case ViewRegion operation:
								if (!producer)
									result = new ViewRegion(result, operation.Operation, operation.Requested);
								producer = false;
								break;
							case BlockExpression block:
								var index = block.Expressions.IndexOf(child);
								if (index < 0)
									return null;
								result = Expression.Block(block.Type, block.Expressions.Skip(index + 1).Prepend(result));
								break;
							case TryExpression guard when guard.Body == child && guard.Handlers.Count == 0:
								break;
							case ConditionalExpression branch when branch.Test != child:
								break;
							case BinaryExpression assign when assign.NodeType == ExpressionType.Assign && assign.Left is ParameterExpression:
								result = assign.Update(assign.Left, null, result);
								break;
							case MethodCallExpression call when call.Method.DeclaringType == typeof(LuaBorrow)
								&& call.Arguments[^1] == child && call.Arguments.Take(call.Arguments.Count - 1).All(a => a is ParameterExpression):
								result = call.Update(null, call.Arguments.SkipLast(1).Append(result));
								break;
							default:
								return null;
						}
					}
					child = parent;
				}
				return null;
			}
		}

		internal sealed class NativePlan
		{
			internal readonly Delegate Run;
			internal NativePlan(Delegate run) => Run = run;
		}

		internal sealed class ViewContinuation
		{
			internal static readonly ParameterExpression Input = Expression.Parameter(typeof(LuaBorrow));
			private readonly Expression suffix;
			private readonly LuaBorrow.Shape[] tokens;
			private readonly ParameterExpression[] views;
			private readonly ParameterExpression[] inputs, captured;
			private Type signature;
			private readonly LabelTarget[] exits;
			private readonly ParameterExpression[] transfers;

			// A nested plan gets explicit references to the caller's existing
			// variables. There is no captured frame and no access to the caller
			// after the synchronous invocation returns.
			internal ViewContinuation(Expression suffix, LuaBorrow.Shape[] tokens, ParameterExpression[] views)
			{
				this.suffix = suffix;
				this.tokens = tokens;
				this.views = views;
				var free = new Variables();
				free.Visit(suffix);
				captured = free.Captured.Where(p => free.Free.Contains(p) && !p.Type.IsByRefLike && !p.IsByRef).ToArray();
				inputs = free.Free.Where(p => p != Input && !views.Contains(p) && !captured.Contains(p)).ToArray();
				exits = free.Jumps.Except(free.Labels).ToArray();
				transfers = exits.Length == 0 ? Array.Empty<ParameterExpression>() : exits
					.Where(t => t.Type != typeof(void)).Select(t => Expression.Variable(t.Type))
					.Prepend(Expression.Variable(typeof(int))).ToArray();
			}

			private sealed class Variables : DynamicExpressionVisitor
			{
				internal readonly HashSet<ParameterExpression> Free = new();
				internal readonly HashSet<ParameterExpression> Captured = new();
				internal readonly HashSet<LabelTarget> Jumps = new(), Labels = new();

				protected override Expression VisitGoto(GotoExpression node)
				{
					Jumps.Add(node.Target);
					return base.VisitGoto(node);
				}

				protected override Expression VisitLabel(LabelExpression node)
				{
					Labels.Add(node.Target);
					return base.VisitLabel(node);
				}
				protected override Expression VisitParameter(ParameterExpression node)
				{
					Free.Add(node);
					return node;
				}

				protected override Expression VisitBlock(BlockExpression node)
				{
					Visit(node.Expressions);
					Free.ExceptWith(node.Variables);
					return node;
				}

				protected override Expression VisitLambda<T>(Expression<T> node)
				{
					var nested = new Variables();
					nested.Visit(node.Body);
					nested.Free.ExceptWith(node.Parameters);
					Captured.UnionWith(nested.Free);
					Free.UnionWith(nested.Free);
					return node;
				}

				protected override CatchBlock VisitCatchBlock(CatchBlock node)
				{
					base.VisitCatchBlock(node);
					Free.Remove(node.Variable);
					return node;
				}
			}

			private sealed class Substitute : DynamicExpressionVisitor
			{
				internal readonly Dictionary<ParameterExpression, Expression> Map = new();
				internal readonly Dictionary<LabelTarget, Func<Expression, Expression>> Exit = new();
				internal LabelTarget Done;

				protected override Expression VisitGoto(GotoExpression node)
					=> Exit.TryGetValue(node.Target, out var transfer)
						? Expression.Block(transfer(Visit(node.Value)), Expression.Goto(Done, Expression.Default(Done.Type), node.Type))
						: base.VisitGoto(node);

				protected override Expression VisitBinary(BinaryExpression node)
				{
					if (node.NodeType == ExpressionType.Assign && node.Left is ParameterExpression variable
						&& Map.TryGetValue(variable, out var item) && item is IndexExpression)
						return Lua.EnsureType(Expression.Assign(item, Lua.EnsureType(Visit(node.Right), typeof(object))), node.Type);
					return base.VisitBinary(node);
				}
				protected override Expression VisitParameter(ParameterExpression node)
					=> Lua.EnsureType(Map.GetValueOrDefault(node, node), node.Type);
			}

			internal Expression Call(Expression plan, Expression[] operands)
			{
				// Ordinary captured locals must be shared with nested Lua
				// closures. The runtime exposes those cells without copying.
				var args = operands.Concat(inputs).Concat(transfers);
				var types = operands.Select(p => p.Type).Concat(inputs.Concat(transfers).Select(p => p.Type.MakeByRefType()));
				if (captured.Length > 0)
				{
					args = args.Append(Expression.RuntimeVariables(captured));
					types = types.Append(typeof(IRuntimeVariables));
				}
				signature = Expression.GetDelegateType(types.Append(suffix.Type).ToArray());
				var run = Expression.Field(Expression.Convert(plan, typeof(NativePlan)), nameof(NativePlan.Run));
				var invoke = Expression.Invoke(Expression.Convert(run, signature), args);
				if (exits.Length == 0)
					return invoke;

				// A continuation cannot jump into its caller. Return the
				// transfer and payload through stack arguments and perform
				// the original jump here, unwinding the owning frame.
				var locals = transfers.ToList();
				var body = new List<Expression> { Expression.Assign(transfers[0], Expression.Constant(0)) };
				ParameterExpression result = null;
				if (suffix.Type == typeof(void))
					body.Add(invoke);
				else
				{
					locals.Add(result = Expression.Variable(suffix.Type));
					body.Add(Expression.Assign(result, invoke));
				}
				int next = 1;
				for (int i = 0; i < exits.Length; i++)
				{
					var destination = exits[i];
					var payload = destination.Type == typeof(void) ? null : transfers[next++];
					body.Add(Expression.IfThen(Expression.Equal(transfers[0], Expression.Constant(i + 1)),
						Expression.Goto(destination, payload)));
				}
				if (result != null)
					body.Add(result);
				return Expression.Block(locals, body);
			}

			internal NativePlan Compile(Expression producer, ParameterExpression[] parameters)
			{
				var view = Expression.Variable(producer.Type);
				var token = new LuaBorrow.Shape(view.Type, false);
				var substitute = new Substitute();
				substitute.Map.Add(Input, Expression.Call(typeof(LuaBorrow), nameof(LuaBorrow.Native), null, Expression.Constant(token)));
				var arguments = inputs.Concat(transfers).Select(p => Expression.Parameter(p.Type.MakeByRefType())).ToArray();
				for (int i = 0; i < inputs.Length; i++)
					substitute.Map.Add(inputs[i], arguments[i]);
				if (captured.Length > 0)
				{
					var cells = Expression.Parameter(typeof(IRuntimeVariables));
					arguments = arguments.Append(cells).ToArray();
					for (int i = 0; i < captured.Length; i++)
						substitute.Map.Add(captured[i], Expression.Property(cells, "Item", Expression.Constant(i)));
				}
				if (exits.Length > 0)
				{
					substitute.Done = Expression.Label(suffix.Type);
					int next = inputs.Length + 1;
					for (int i = 0; i < exits.Length; i++)
					{
						var signal = Expression.Assign(arguments[inputs.Length], Expression.Constant(i + 1));
						var payload = exits[i].Type == typeof(void) ? null : arguments[next++];
						substitute.Exit.Add(exits[i], value => payload == null ? signal :
							Expression.Block(Expression.Assign(payload, value), signal));
					}
				}
				var active = parameters.Skip(parameters.Length - views.Length).ToArray();
				for (int i = 0; i < views.Length; i++)
					substitute.Map.Add(views[i], active[i]);
				var tail = new ViewCompiler(tokens.Append(token).ToArray(), active.Append(view).ToArray()).Visit(substitute.Visit(suffix));
				if (substitute.Done != null)
					tail = Expression.Label(substitute.Done, tail);
				var body = Expression.Block(new[] { view }, Expression.Assign(view, producer), GuardViewScope(tail));
				return new NativePlan(Expression.Lambda(signature, body, parameters.Concat(arguments)).Compile());
			}
		}
	}
}
