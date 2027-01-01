using System;
using System.Collections.Generic;
using System.Dynamic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;

namespace Neo.IronLua
{
	internal static partial class Parser
	{
		// Lower before mapping address-taken locals to LuaReference. Most of the
		// tree still expects ordinary values. Object/Results/Reference form
		// explicit escape boundaries; only a known stack consumer removes one.
		private sealed class BorrowLowering : DynamicExpressionVisitor
		{
			private readonly GlobalScope root;
			private readonly Dictionary<ParameterExpression, ParameterExpression> storage = new();
			private readonly Dictionary<ParameterExpression, int> active = new();
			private int scopeDepth;

			internal BorrowLowering(GlobalScope root, LambdaExpression chunk)
			{
				this.root = root;
				// A backedge can read a location before its first rebinding in
				// tree order. Reserve storage at the declaration even for nil.
				if (root.Rebound.Count != 0)
					root.Rebound.ExceptWith(new OrdinaryCopies(root).Analyze(chunk));
			}

			// A cycle of local copies (including parallel assignment temporaries)
			// cannot create a location. Propagate any uncertain write through the
			// entire cycle, independent of branch and iteration order.
			private sealed class OrdinaryCopies : DynamicExpressionVisitor
			{
				private readonly HashSet<ParameterExpression> ordinary;
				private readonly Dictionary<ParameterExpression, List<ParameterExpression>> copies = new();
				private readonly Queue<ParameterExpression> pending = new();

				internal OrdinaryCopies(GlobalScope root)
				{
					ordinary = new(root.BorrowLocals);
					if (root.AssignmentTemps != null)
						ordinary.UnionWith(root.AssignmentTemps);
					ordinary.ExceptWith(root.Captures);
					ordinary.ExceptWith(root.Declared.Keys);
					if (root.References != null)
						ordinary.ExceptWith(root.References.Addressed);
				}

				internal HashSet<ParameterExpression> Analyze(LambdaExpression chunk)
				{
					Visit(chunk);
					while (pending.TryDequeue(out var source))
						if (copies.TryGetValue(source, out var targets))
							foreach (var target in targets)
								if (ordinary.Remove(target))
									pending.Enqueue(target);
					return ordinary;
				}

				protected override Expression VisitBinary(BinaryExpression node)
				{
					if (node.NodeType == ExpressionType.Assign && node.Left is ParameterExpression target
						&& ordinary.Contains(target) && MayCarryLocation(node.Right))
					{
						if (node.Right is ParameterExpression source && ordinary.Contains(source))
						{
							if (!copies.TryGetValue(source, out var targets))
								copies.Add(source, targets = new());
							targets.Add(target);
						}
						else if (node.Right is not UnaryExpression { NodeType: ExpressionType.Convert, Method: null } box
							|| !LuaEmit.IsLuaNumber(box.Operand.Type))
						{
							ordinary.Remove(target);
							pending.Enqueue(target);
						}
					}
					return base.VisitBinary(node);
				}
			}

			// Operators have ordinary object results even when a CLR overload
			// was selected. Avoid introducing a try/finally in scalar loops,
			// whose method bodies can be serialized by the Lua dump writer.
			internal static bool MayCarryLocation(Expression input)
			{
				if (input.Type != typeof(object) && input.Type != typeof(LuaResult))
					return false;
				if (input is DynamicExpression site)
				{
					var operation = (site.Binder as LuaModuleBinder)?.Binder ?? site.Binder;
					return operation is not (UnaryOperationBinder or BinaryOperationBinder);
				}
				return input is not (ConstantExpression or DefaultExpression);
			}

			private static Expression Call(string name, params Expression[] args)
				=> Expression.Call(typeof(LuaBorrow), name, null, args);

			private static Expression Slot(Expression expr)
			{
				// The last positional argument can be a LuaResult widened to
				// object for expansion. A live slot is still one typed argument.
				if (expr is UnaryExpression { NodeType: ExpressionType.Convert, Method: null } cast
					&& cast.Type == typeof(object) && cast.Operand.Type == typeof(LuaResult))
					expr = cast.Operand;
				return expr is MethodCallExpression call && call.Method.DeclaringType == typeof(LuaBorrow)
					&& call.Method.Name is nameof(LuaBorrow.Object) or nameof(LuaBorrow.Results) or nameof(LuaBorrow.Reference)
					? call.Arguments[0] : null;
			}

			private static Expression Wrap(Expression slot, Type type)
				=> Call(type == typeof(LuaResult) ? nameof(LuaBorrow.Results)
					: type == typeof(LuaReference) ? nameof(LuaBorrow.Reference) : nameof(LuaBorrow.Object), slot);

			private static Expression Value(Expression expr)
				=> Call(nameof(LuaBorrow.Value), Lua.EnsureType(expr, typeof(object)));

			private static Expression Tag(Expression slot)
				=> Expression.Field(slot, nameof(LuaBorrow.Tag));

			private static Expression Live(Expression slot)
				=> Expression.TypeIs(Tag(slot), typeof(LuaBorrow.Shape));

			private static Expression Assign(Expression slot, Expression value)
				=> Call(nameof(LuaBorrow.Assign), slot, value);

			internal static Expression WithStorage(IEnumerable<ParameterExpression> slots, Expression body)
			{
				var cleanup = slots.Select(s => Assign(s, Expression.Default(typeof(LuaBorrow))));
				var initialize = slots.Select(s => (Expression)Expression.Assign(s, Expression.Default(typeof(LuaBorrow))));
				return Expression.Block(slots, initialize.Append(Expression.TryFinally(body, Expression.Block(cleanup))));
			}

			protected override Expression VisitBlock(BlockExpression node)
			{
				var previous = scopeDepth;
				var lexical = node.Variables.Any(root.BorrowLocals.Contains);
				if (lexical)
					scopeDepth++;
				foreach (var variable in node.Variables)
					active.Add(variable, scopeDepth);
				var body = Visit(node.Expressions).ToArray();
				var slots = node.Variables.Where(storage.ContainsKey).Select(v => storage[v]).ToArray();
				foreach (var variable in node.Variables)
					active.Remove(variable);
				var output = body.Length != 0 && node.Type == body[^1].Type ? Slot(body[^1]) : null;
				if (output != null)
					body[^1] = output;
				Expression block = output == null ? node.Update(node.Variables, body) : Expression.Block(node.Variables, body);
				// A multi-declaration stores through compiler temporaries.
				// Its final consumer is the surrounding declaring scope.
				var forwards = root.AssignmentTemps != null && node.Variables.Any(root.AssignmentTemps.Contains);
				// A temporary receiver block can forward a native result to the
				// enclosing operation or local. Keep its typed continuation alive
				// through that consumer instead of returning just the slot token.
				if (root.HasViewAccess && !forwards && (slots.Length > 0 || node.Variables.Any(root.Captures.Contains)))
					block = new ViewRegion(block, operation: !lexical && output != null, stores: slots, scopeDepth: scopeDepth);
				scopeDepth = previous;
				if (slots.Length > 0)
					block = WithStorage(slots, block);
				return output == null ? block : Wrap(block, node.Type);
			}

			protected override Expression VisitTry(TryExpression node)
			{
				// Stop at the protected body. A Lua closer or exception filter
				// belongs to its original frame and must execute only there.
				var depth = ++scopeDepth;
				var visited = (TryExpression)base.VisitTry(node);
				scopeDepth--;
				return root.HasViewAccess ? visited.Update(new ViewRegion(visited.Body, scopeDepth: depth), visited.Handlers,
					visited.Finally, visited.Fault) : visited;
			}

			protected override Expression VisitUnary(UnaryExpression node)
			{
				// A by-value parameter reads the declared struct without exporting
				// a live reference. Object parameters still require a real box.
				if (node is { NodeType: ExpressionType.Convert, Method: null } && node.Type.IsValueType
					&& ArgumentLocal(node.Operand) is { } local && root.Declared.TryGetValue(local, out var type)
					&& type == node.Type && storage.TryGetValue(local, out var slot))
					return Expression.Condition(Live(slot), Expression.Call(typeof(LuaBorrow), nameof(LuaBorrow.Read), new[] { type }, slot), node);
				return base.VisitUnary(node);
			}

			protected override Expression VisitParameter(ParameterExpression node)
			{
				var local = root.References?.LocalOf(node) ?? node;
				if (!storage.TryGetValue(local, out var slot))
					return node;
				return Wrap(Expression.Condition(Live(slot), slot, Value(node)), node.Type);
			}

			protected override Expression VisitBinary(BinaryExpression node)
			{
				if (node.NodeType == ExpressionType.Assign && node.Left.Type.IsByRefLike
					&& root.ConversionInput(node) is Expression source && Slot(Visit(source)) is Expression slotInput)
				{
					root.HasViewAccess = true;
					return node.Update(node.Left, null, new ViewRegion(slotInput, requested: node.Left.Type,
						variableName: ((ParameterExpression)node.Left).Name));
				}
				if (node.NodeType != ExpressionType.Assign || node.Left is not ParameterExpression local
					|| !active.TryGetValue(local, out var destination) || local.Type != typeof(object) && local.Type != typeof(LuaResult) && local.Type != typeof(LuaReference))
					return base.VisitBinary(node);
				var input = root.ConversionInput(node);
				var right = Visit(input ?? node.Right);
				var value = Slot(right);
				var hasSlot = storage.TryGetValue(local, out var slot);
				if (value == null && !hasSlot && !root.Rebound.Contains(local))
					return input == null ? node.Update(local, node.Conversion, right) : node.Update(local, node.Conversion, Visit(node.Right));

				Expression Ordinary(Expression expression)
				{
					if (input == null)
						return node.Update(local, node.Conversion, expression);
					return Expression.Assign(local, CheckStructType(root, null, expression, root.Declared[local]));
				}

				if (root.Captures.Contains(local))
					return Ordinary(value == null ? right : Call(nameof(LuaBorrow.Capture), value));
				if (!root.BorrowLocals.Contains(local) && local.Name != null)
					return Ordinary(right);

				// The first store in tree order is the declaration, even when
				// that declaration runs repeatedly. Only subsequent user stores
				// must match the current view. Transfers clear the old slot.
				if (!hasSlot)
					storage.Add(local, slot = Expression.Variable(typeof(LuaBorrow), "#borrow"));
				var rebind = hasSlot && root.BorrowLocals.Contains(local) && node.Right != Scope.ClearBinding && !root.Declared.ContainsKey(local);
				// A static alias fails before CheckRebind. Supply the live slot
				// so its diagnostic can still name the destination's pinned type.
				if (rebind && right is MethodCallExpression copy && copy.Method.DeclaringType == typeof(LuaBorrow)
					&& copy.Method.Name == nameof(LuaBorrow.RejectViewCopy))
					right = copy.Update(null, new[] { copy.Arguments[0], copy.Arguments[1], slot });
				if (rebind && value == null)
					value = Value(right);
				var temp = Expression.Variable(typeof(LuaBorrow));
				var clear = Assign(slot, Expression.Default(typeof(LuaBorrow)));
				Expression OrdinaryStore(Expression expr)
				{
					var result = Expression.Variable(local.Type);
					return Expression.Block(new[] { result }, Expression.Assign(result, Ordinary(expr)), clear, result);
				}
				if (value == null)
					return OrdinaryStore(right);

				Expression sourceSlot = temp;
				if (root.BorrowLocals.Contains(local) && scopeDepth > destination)
					sourceSlot = Call(nameof(LuaBorrow.Outer), temp, Expression.Constant(destination));
				Expression bind = Assign(slot, rebind ? temp : sourceSlot);
				if (root.Declared.TryGetValue(local, out var declared))
					bind = Expression.IfThenElse(Expression.Equal(Expression.Field(Expression.Convert(Tag(temp), typeof(LuaBorrow.Shape)),
						nameof(LuaBorrow.Shape.Type)), Expression.Constant(declared, typeof(Type))), bind,
						Lua.ThrowExpression("Incompatible scoped borrow type.", typeof(void)));
				Expression store = Expression.Condition(Live(temp),
					Expression.Block(bind, Expression.Default(local.Type)),
					OrdinaryStore(Wrap(temp, right.Type)));
				if (rebind)
					store = Expression.Block(Call(nameof(LuaBorrow.CheckRebind), slot, sourceSlot, Expression.Constant(local.Name, typeof(string))), store);
				return Expression.Block(new[] { temp }, Expression.Assign(temp, value), store);
			}

			protected override Expression VisitConditional(ConditionalExpression node)
			{
				var test = Visit(node.Test);
				var yes = Visit(node.IfTrue);
				var no = Visit(node.IfFalse);
				if (node.Type != typeof(void) && (Slot(yes) != null || Slot(no) != null))
					return Wrap(Expression.Condition(test, Slot(yes) ?? Value(yes), Slot(no) ?? Value(no)), node.Type);
				return node.Update(test, yes, no);
			}

			protected override Expression VisitTypeBinary(TypeBinaryExpression node)
			{
				var value = Visit(node.Expression);
				return node.Update(node.TypeOperand == typeof(LuaTable) && Slot(value) is Expression slot ? Tag(slot) : value);
			}

			// A call may yield a real Lua result list or a single borrowed value.
			// Adjust only the ordinary arm. Never allocate a list for a borrow.
			private static Expression Adjust(Expression operand, Type result, Func<Expression, Expression> convert)
			{
				var slot = Expression.Variable(typeof(LuaBorrow));
				return Wrap(Expression.Block(new[] { slot }, Expression.Assign(slot, Slot(operand)),
					Expression.Condition(Live(slot), slot, Value(convert(Wrap(slot, operand.Type))))), result);
			}

			protected override Expression VisitNew(NewExpression node)
			{
				if (node.Type == typeof(LuaReference))
				{
					var source = Visit(node.Arguments[0]);
					if (Slot(source) != null)
						return Adjust(source, node.Type, x => node.Update(node.Arguments.Skip(1).Prepend(x)));
					return node.Update(node.Arguments.Skip(1).Prepend(source));
				}
				return base.VisitNew(node);
			}

			protected override Expression VisitMethodCall(MethodCallExpression node)
			{
				if (node.Method.DeclaringType == typeof(LuaStruct)
					&& node.Method.Name is nameof(LuaStruct.Export) or nameof(LuaStruct.TableValue) or nameof(LuaStruct.TableOperand))
				{
					var source = Visit(node.Arguments[0]);
					if (Slot(source) is Expression slot)
					{
						root.HasViewAccess = true;
						var destination = node.Method.Name switch
						{
							nameof(LuaStruct.TableOperand) => BoxTarget.TableOperand,
							nameof(LuaStruct.TableValue) => BoxTarget.TableValue,
							_ => BoxTarget.Object
						};
						return new ViewRegion(slot, requested: typeof(object), destination: destination);
					}
					return node.Update(null, new[] { source });
				}
				if (node.Method.DeclaringType == typeof(LuaDeconstruction) && node.Method.Name == nameof(LuaDeconstruction.ExpandAssignment))
				{
					var input = node.Arguments[0];
					if (input is UnaryExpression { NodeType: ExpressionType.Convert, Method: null } box && box.Operand.Type == typeof(LuaResult))
						input = box.Operand;
					var value = Visit(input);
					if (Slot(value) is Expression slot)
						return Wrap(Expression.Call(typeof(LuaDeconstruction), nameof(LuaDeconstruction.ExpandSlot), null,
							slot, node.Arguments[1], Visit(node.Arguments[2]), node.Arguments[3]), node.Type);
					return node.Update(null, node.Arguments.Skip(1).Select(Visit).Prepend(Lua.EnsureType(value, typeof(object))));
				}
				if (node.Method == Lua.ResultFromValueMethodInfo)
				{
					var operand = Visit(node.Arguments[0]);
					if (Slot(operand) != null)
						return Adjust(operand, node.Type, x => Expression.Call(node.Method, x));
					return node.Update(null, new[] { operand });
				}
				if (node.Method.DeclaringType == typeof(LuaEmit) && node.Method.Name == "GetArgument"
					&& node.Arguments[0] is UnaryExpression cast && node.Arguments[1] is ConstantExpression { Value: int index })
				{
					var source = Visit(cast.Operand);
					// Preserve unchanged assignment nodes. Reference lowering
					// uses their original identities to check pinned values.
					Expression Read(Expression list) => node.Update(null, new[] { cast.Update(list), node.Arguments[1] });
					if (Slot(source) is not Expression slot)
						return Read(source);
					if (index == 0)
						return Adjust(source, node.Type, Read);
					// A live slot represents exactly one value. Later results are nil.
					var temp = Expression.Variable(typeof(LuaBorrow));
					return Expression.Block(new[] { temp }, Expression.Assign(temp, slot),
						Expression.Condition(Live(temp), Expression.Default(node.Type), Read(Wrap(temp, source.Type))));
				}
				return base.VisitMethodCall(node);
			}

			protected override Expression VisitDynamic(DynamicExpression node)
			{
				var wrapper = node.Binder as LuaModuleBinder;
				var binder = wrapper?.Binder ?? node.Binder;
				var args = Visit(node.Arguments).ToArray();
				if (binder is ConvertBinder && node.Type == typeof(bool) && Slot(args[0]) is Expression value)
				{
					var temp = Expression.Variable(typeof(LuaBorrow));
					return Expression.Block(new[] { temp }, Expression.Assign(temp, value), Expression.OrElse(Live(temp),
						node.Update(args.Skip(1).Prepend(Wrap(temp, args[0].Type)))));
				}
				if (binder is ConvertBinder && (node.Type == typeof(object) || node.Type == typeof(LuaResult)) && Slot(args[0]) != null)
					return Adjust(args[0], node.Type, x => node.Update(args.Skip(1).Prepend(x)));
				if (binder is not (GetMemberBinder or SetMemberBinder or GetIndexBinder or SetIndexBinder or InvokeMemberBinder or InvokeBinder)
					|| args[0] == root.Environment && !args.Any(a => Slot(a) != null))
					return node.Update(args);

				var count = wrapper == null ? args.Length : args.Length - 1;
				var types = args.Take(count).Select(a => a.Type).ToArray();
				root.HasViewAccess = true;
				var operands = new Expression[count];
				var fallback = new Expression[args.Length];
				var variables = new List<ParameterExpression>();
				var guarded = new List<ParameterExpression>();
				var statements = new List<Expression>();
				for (int i = 0; i < count; i++)
				{
					if (Slot(args[i]) is Expression slot)
					{
						var temp = Expression.Variable(typeof(LuaBorrow));
						guarded.Add(temp);
						// Finish any nested selection before taking the address
						// of the guarded slot. Control flow inside a ref argument
						// can force the expression compiler to spill a copy.
						var source = Expression.Variable(typeof(LuaBorrow));
						variables.Add(source);
						statements.Add(Expression.Assign(source, slot));
						statements.Add(Assign(temp, source));
						operands[i] = temp;
						fallback[i] = Wrap(temp, args[i].Type);
					}
					else
					{
						var temp = Expression.Variable(args[i].Type);
						variables.Add(temp);
						statements.Add(Expression.Assign(temp, args[i]));
						operands[i] = Value(temp);
						fallback[i] = temp;
					}
				}
				Expression module = Expression.Constant(null, typeof(Assembly));
				if (wrapper != null)
					module = fallback[^1] = args[^1];
				// Keep the same unboxed integer arguments as the ordinary call
				// site. Its DLR restrictions already handle both integer widths.
				var descriptors = operands.Select((a, i) => a is ParameterExpression ? Tag(a)
					: types[i] == typeof(LuaInteger) ? fallback[i] : Lua.EnsureType(fallback[i], typeof(object)));
				Expression enabled = null;
				if (binder is InvokeBinder)
				{
					// Only a real CLR delegate can produce a native return.
					enabled = Expression.TypeIs(operands[0] is ParameterExpression receiver ? Tag(receiver) : fallback[0], typeof(Delegate));
					foreach (var guard in guarded)
						enabled = Expression.OrElse(Live(guard), enabled);
				}
				var write = binder is SetIndexBinder or SetMemberBinder;
				var ordinary = node.Update(fallback);
				// Lua assignments have no result. Avoid carrying an otherwise dead
				// value in a byref-like return slot across the next collection.
				Expression result = write ? Expression.Block(ordinary, Expression.Default(typeof(LuaBorrow))) : Value(ordinary);
				statements.Add(new ViewAccess(root.Runtime, binder, wrapper, types, descriptors.Append(module).ToArray(),
					operands, result, enabled));
				if (write)
				{
					foreach (var variable in variables)
						if (!variable.Type.IsValueType)
							statements.Add(Expression.Assign(variable, Expression.Default(variable.Type)));
					statements.Add(Expression.Default(typeof(LuaBorrow)));
				}
				Expression body = Expression.Block(variables, statements);
				if (guarded.Count != 0)
					body = WithStorage(guarded, body);
				return Wrap(new ViewRegion(body, operation: true), node.Type);
			}
		}
	}
}
