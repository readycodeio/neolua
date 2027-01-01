using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;

namespace Neo.IronLua
{
	internal static partial class Parser
	{
		// Analyze the bound tree so that a later assignment or capture can veto
		// a specialization without changing how any Lua call was originally bound.
		private sealed class LocalInference : DynamicExpressionVisitor
		{
			private sealed class Binding
			{
				internal int Depth;
				internal readonly List<Expression> Writes = new();
				internal readonly List<DynamicExpression> Reads = new();
			}

			private int depth;
			private readonly List<ParameterExpression> initializationOrder = new();
			private readonly Dictionary<ParameterExpression, Binding> bindings = new();

			internal void Register(ParameterExpression local)
				=> bindings.Add(local, new Binding());

			private static object Binder(DynamicExpression call)
				=> call.Binder is LuaModuleBinder module ? module.Binder : call.Binder;

			internal static bool IsCandidate(Expression value)
				=> value.Type.IsValueType && !value.Type.IsByRefLike
					|| value is DynamicExpression call && Binder(call) is Lua.LuaGetMemberBinder;

			internal LambdaExpression Optimize(LambdaExpression chunk, ReferenceLocals references)
			{
				if (references != null)
					foreach (var local in references.Addressed)
						bindings.Remove(local);
				Visit(chunk);
				var rewrite = new Rewrite(bindings);
				// Loop bindings can be registered after the body is parsed. Infer
				// them first so their fields can initialize locals inside the loop.
				foreach (var local in initializationOrder)
					if (bindings.TryGetValue(local, out var binding))
						rewrite.Infer(local, binding);
				return rewrite.Apply(chunk);
			}

			protected override Expression VisitLambda<T>(Expression<T> node)
			{
				depth++;
				Visit(node.Body);
				depth--;
				return node;
			}

			protected override Expression VisitBlock(BlockExpression node)
			{
				foreach (var local in node.Variables)
					if (bindings.TryGetValue(local, out var binding))
						binding.Depth = depth;
				Visit(node.Expressions);
				return node;
			}

			protected override Expression VisitBinary(BinaryExpression node)
			{
				if (node.NodeType != ExpressionType.Assign || node.Left is not ParameterExpression local
					|| !bindings.TryGetValue(local, out var binding) || binding.Depth != depth)
					return base.VisitBinary(node);
				if (binding.Writes.Count == 0)
					initializationOrder.Add(local);
				binding.Writes.Add(node.Right);
				Visit(node.Right);
				return node;
			}

			protected override Expression VisitDynamic(DynamicExpression node)
			{
				foreach (var argument in node.Arguments)
				{
					if (argument is ParameterExpression local && bindings.TryGetValue(local, out var binding) && binding.Depth == depth)
						binding.Reads.Add(node);
					else
						Visit(argument);
				}
				return node;
			}

			protected override Expression VisitParameter(ParameterExpression node)
			{
				// Any other use (including an alias, escape, or capture) can
				// observe the original box or the binding's storage identity.
				bindings.Remove(node);
				return node;
			}

			private sealed class Rewrite : DynamicExpressionVisitor
			{
				private readonly Dictionary<ParameterExpression, Binding> bindings;
				private readonly Dictionary<ParameterExpression, ParameterExpression> storage = new();
				private readonly Dictionary<DynamicExpression, Expression> members = new();

				internal Rewrite(Dictionary<ParameterExpression, Binding> bindings)
					=> this.bindings = bindings;

				internal LambdaExpression Apply(LambdaExpression chunk)
					=> storage.Count == 0 ? chunk : (LambdaExpression)Visit(chunk);

				// Only unwrap a fresh box. In particular a returned object may
				// already be a mutable alias, even if its runtime type is known.
				private static Expression Unbox(Expression value)
					=> value switch
					{
						UnaryExpression { NodeType: ExpressionType.Convert, Method: null } box
							when box.Type == typeof(object) && box.Operand.Type.IsValueType => box.Operand,
						MethodCallExpression box when box.Method.DeclaringType == typeof(LuaStruct)
							&& box.Method.Name == nameof(LuaStruct.Box) => box.Arguments[0],
						_ => null
					};

				private Expression Input(Expression value)
					=> value is DynamicExpression read && members.TryGetValue(read, out var member) ? member : Unbox(value);

				private static bool Number(Expression value)
					=> value != null && LuaEmit.IsLuaNumber(value.Type);

				// The other operand may be declared later than this local. A numeric
				// read is safe only when every possible value is numeric, even if the
				// other binding ultimately stays dynamic.
				private bool NumericOperand(Expression value)
					=> value is ParameterExpression variable
						? bindings.TryGetValue(variable, out var other) && other.Writes.Count != 0
							&& other.Writes.All(write => Number(Input(write)))
						: Number(Input(value));

				private static bool Arithmetic(ExpressionType op)
					=> op is ExpressionType.Add or ExpressionType.Subtract or ExpressionType.Multiply;

				internal void Infer(ParameterExpression local, Binding binding)
				{
					if (binding.Writes.Count == 0 || binding.Reads.Count == 0)
						return;
					var type = Input(binding.Writes[0])?.Type;
					if (type == null || LuaEmit.IsDynamicType(type) || Nullable.GetUnderlyingType(type) != null
						|| binding.Writes.Any(write => Input(write)?.Type != type))
						return;

					var slot = Expression.Variable(type, local.Name);
					var reads = new Dictionary<DynamicExpression, Expression>();
					foreach (var read in binding.Reads)
					{
						switch (Binder(read))
						{
							case Lua.LuaGetMemberBinder get when LuaStruct.IsStruct(type):
								// Keep the dynamic path for module-dependent access, methods,
								// and getters that need a defensive copy of the snapshot.
								if (LuaEmit.TryGetMember(slot, type, get.Name, false, out var result, lua: get.Lua) != LuaTryGetMemberReturn.ValidExpression
									|| result is not MemberExpression member || member.Expression != slot
									|| member.Type.IsByRef || member.Type.IsByRefLike
									|| LuaEmit.TryGetMember(slot, type, get.Name, false, out var privileged, LuaMemberAccess.All, lua: get.Lua) != LuaTryGetMemberReturn.ValidExpression
									|| privileged is not MemberExpression other || other.Member != member.Member)
									return;
								reads[read] = member;
								break;
							case Lua.LuaConvertBinder convert when convert.Type == type && type.IsPrimitive:
								break;
							case Lua.LuaBinaryOperationBinder op when Arithmetic(op.Operation) && Number(slot):
								if (!NumericOperand(read.Arguments[read.Arguments[0] == local ? 1 : 0]))
									return;
								break;
							default:
								return;
						}
					}
					storage.Add(local, slot);
					foreach (var read in reads)
						members[read.Key] = read.Value;
				}

				protected override Expression VisitBlock(BlockExpression node)
					=> node.Update(node.Variables.Select(v => storage.GetValueOrDefault(v, v)), Visit(node.Expressions));

				protected override Expression VisitBinary(BinaryExpression node)
				{
					if (node.NodeType != ExpressionType.Assign || node.Left is not ParameterExpression local || !storage.TryGetValue(local, out var slot))
						return base.VisitBinary(node);

					// Parser-emitted assignments are statements. Preserve the enclosing
					// block's result type without allocating a discarded box.
					return Expression.Block(Expression.Assign(slot, Visit(Input(node.Right))), Expression.Default(typeof(object)));
				}

				protected override Expression VisitParameter(ParameterExpression node)
					=> storage.TryGetValue(node, out var slot) ? Lua.EnsureType(slot, typeof(object)) : node;

				protected override Expression VisitDynamic(DynamicExpression node)
				{
					if (members.TryGetValue(node, out var member))
						return Lua.EnsureType(member, typeof(object));

					var call = (DynamicExpression)base.VisitDynamic(node);
					if (call == node)
						return node;

					var left = Unbox(call.Arguments[0]);
					if (Binder(call) is Lua.LuaConvertBinder && left?.Type == node.Type && node.Type.IsPrimitive)
						return left;
					if (Binder(call) is Lua.LuaBinaryOperationBinder op && Arithmetic(op.Operation) && Number(left))
					{
						var right = Unbox(call.Arguments[1]);
						if (Number(right))
						{
							try
							{
								return Lua.EnsureType(LuaEmit.BinaryOperationExpression(op.Lua, op.Operation,
									left, left.Type, right, right.Type, false), typeof(object));
							}
							catch (LuaEmitException)
							{
								// Some numeric pairs (e.g. int and ulong) have no operator.
								// Only the executed branch may report a binding failure.
								return call;
							}
						}
					}
					return call;
				}
			}
		}
	}
}
