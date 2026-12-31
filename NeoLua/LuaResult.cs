#region -- copyright --
//
// Licensed to the Apache Software Foundation (ASF) under one
// or more contributor license agreements.  See the NOTICE file
// distributed with this work for additional information
// regarding copyright ownership.  The ASF licenses this file
// to you under the Apache License, Version 2.0 (the
// "License"); you may not use this file except in compliance
// with the License.  You may obtain a copy of the License at
// 
//   http://www.apache.org/licenses/LICENSE-2.0
// 
// Unless required by applicable law or agreed to in writing,
// software distributed under the License is distributed on an
// "AS IS" BASIS, WITHOUT WARRANTIES OR CONDITIONS OF ANY
// KIND, either express or implied.  See the License for the
// specific language governing permissions and limitations
// under the License.
//
#endregion
using System;
using System.Dynamic;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using System.Text;

namespace Neo.IronLua
{
	#region -- class LuaResult --------------------------------------------------------

	/// <summary>Dynamic result object for lua functions.</summary>
	public sealed class LuaResult : ILuaValues, IDynamicMetaObjectProvider, System.Collections.IEnumerable, System.Collections.ICollection, IConvertible
	{
		#region -- enum CopyMode ------------------------------------------------------

		internal enum CopyMode
		{
			None
		} // enum CopyMode

		#endregion

		#region -- class LuaResultMetaObject ------------------------------------------

		/// <summary>Redirect mainly all calls to a dynamic expression, because 
		/// e.g. CSharp binder doesn't look for the DynamicMetaObjectProvider interface and 
		/// LuaResult only stores Object's.</summary>
		private class LuaResultMetaObject : DynamicMetaObject
		{
			public LuaResultMetaObject(Expression expression, object value)
				: base(expression, BindingRestrictions.Empty, value)
			{
			} // ctor

			private Expression GetValuesExpression()
				=> Expression.Property(Expression.Convert(Expression, typeof(LuaResult)), Lua.ResultValuesPropertyInfo);

			private Expression GetFirstResultExpression(CallSiteBinder binder)
				=> binder is ILuaBinder
					? LuaEmit.GetResultExpression(Expression, 0)
					: Expression.Property(Expression.Convert(Expression, typeof(LuaResult)), nameof(LuaResult.Value));

			private DynamicMetaObject GetTargetDynamicCall(CallSiteBinder binder, Type typeReturn, Expression[] exprs)
			{
				return new DynamicMetaObject(
					DynamicExpression.Dynamic(binder, typeReturn, exprs),
					Restrictions.Merge(BindingRestrictions.GetTypeRestriction(Expression, typeof(LuaResult)))
				);
			} // func GetTargetDynamicCall

			private DynamicMetaObject GetTargetDynamicCall(CallSiteBinder binder, Type typeReturn)
			{
				return GetTargetDynamicCall(binder, typeReturn,
					new Expression[] { GetFirstResultExpression(binder) }
				);
			} // func GetTargetDynamicCall

			private DynamicMetaObject GetTargetDynamicCall(CallSiteBinder binder, Type typeReturn, DynamicMetaObject arg)
			{
				return GetTargetDynamicCall(binder, typeReturn,
					new Expression[]
					{
						GetFirstResultExpression(binder),
						Lua.EnsureType(arg.Expression, typeof(object))
					}
				);
			} // func GetTargetDynamicCall

			private DynamicMetaObject GetTargetDynamicCall(CallSiteBinder binder, Type typeReturn, DynamicMetaObject[] args)
			{
				return GetTargetDynamicCall(binder, typeReturn,
					LuaEmit.CreateDynamicArgs(GetFirstResultExpression(binder), typeof(object), args, mo => mo.Expression, mo => mo.LimitType)
				);
			} // func GetTargetDynamicCall

			public override DynamicMetaObject BindConvert(ConvertBinder binder)
			{
				var restrictions = Restrictions.Merge(BindingRestrictions.GetTypeRestriction(Expression, typeof(LuaResult)));
				var v = (LuaResult)Value;
				if (binder.Type == typeof(LuaResult))
					return new DynamicMetaObject(Expression.Convert(this.Expression, binder.ReturnType), restrictions, Value);
				else if (binder.Type == typeof(object[]))
					return new DynamicMetaObject(GetValuesExpression(), restrictions, v.result);
				else
					return new DynamicMetaObject(DynamicExpression.Dynamic(binder, binder.Type, GetFirstResultExpression(binder)), restrictions);
			} // func BindConvert

			public override DynamicMetaObject BindGetIndex(GetIndexBinder binder, DynamicMetaObject[] indexes)
				=> base.BindGetIndex(binder, indexes);

			public override DynamicMetaObject BindSetIndex(SetIndexBinder binder, DynamicMetaObject[] indexes, DynamicMetaObject value)
			{
				return GetTargetDynamicCall(binder, binder.ReturnType,
					LuaEmit.CreateDynamicArgs(GetFirstResultExpression(binder), typeof(object), indexes, value, mo => mo.Expression, mo => mo.LimitType)
				);
			} // func BindSetIndex

			public override DynamicMetaObject BindGetMember(GetMemberBinder binder)
				=> GetTargetDynamicCall(binder, binder.ReturnType);

			public override DynamicMetaObject BindSetMember(SetMemberBinder binder, DynamicMetaObject value)
				=> GetTargetDynamicCall(binder, binder.ReturnType, value);

			public override DynamicMetaObject BindInvoke(InvokeBinder binder, DynamicMetaObject[] args)
				=> GetTargetDynamicCall(binder, binder.ReturnType, args);

			public override DynamicMetaObject BindInvokeMember(InvokeMemberBinder binder, DynamicMetaObject[] args)
				=> GetTargetDynamicCall(binder, binder.ReturnType, args);

			public override DynamicMetaObject BindUnaryOperation(UnaryOperationBinder binder)
				=> GetTargetDynamicCall(binder, binder.ReturnType);

			public override DynamicMetaObject BindBinaryOperation(BinaryOperationBinder binder, DynamicMetaObject arg)
				=> GetTargetDynamicCall(binder, binder.ReturnType, arg);
		} // class LuaResultMetaObject

		#endregion

		private readonly object[] result;

		#region -- Ctor/Dtor/MO -------------------------------------------------------

		/// <summary>Creates a empty result-object.</summary>
		public LuaResult()
		{
			result = emptyArray;
		} // ctor

		/// <summary>Creates a empty result-object.</summary>
		/// <param name="v">One result value</param>
		public LuaResult(object v)
		{
			if (v != null && v.GetType() == typeof(object[]))
				result = CopyResult((object[])v);
			else if (v is LuaResult r)
				result = r.result;
			else if (v is ILuaValues lv)
				result = lv.Values;
			else
				result = new object[] { v };
		} // ctor

		internal LuaResult(CopyMode copyMode, object[] values)
		{
			if (copyMode != CopyMode.None)
				throw new ArgumentOutOfRangeException(nameof(copyMode));

			result = values;
		} // ctor

		/// <summary>Creates a empty result-object.</summary>
		/// <param name="values">Result values</param>
		public LuaResult(params object[] values)
			=> result = CopyResult(values);

		/// <summary></summary>
		/// <returns></returns>
		public override string ToString()
		{
			if (result == null)
				return "<Empty>";
			else
			{
				var sb = new StringBuilder();
				for (var i = 0; i < 10 && i < result.Length; i++)
				{
					if (i > 0)
						sb.Append(", ");
					sb.Append('{').Append(result[i]).Append('}');
				}
				return sb.ToString();
			}
		} // func ToString

		// Only materialize CLR numbers when results leave Lua. A result list can
		// be shared with a Lua caller, so never replace its original slots.
		private object[] HostValues()
		{
			object[] converted = null;
			for (var i = 0; i < result.Length; i++)
			{
				if (result[i] is LuaInteger integer)
				{
					converted ??= (object[])result.Clone();
					converted[i] = LuaInteger.Compact(integer.Value);
				}
			}
			return converted ?? result;
		}

		// Only used for fresh library results such as byte offsets and captures.
		internal LuaResult WithLuaIntegers()
		{
			for (var i = 0; i < result.Length; i++)
				if (result[i] is int n)
					result[i] = new LuaInteger(n);
				else if (result[i] is long wide)
					result[i] = new LuaInteger(wide);
			return this;
		}

		// A CLR array is one Lua value. Expand only actual result lists and varargs.
		// Keep the public array-expanding constructor for existing .NET callers.
		internal static LuaResult FromValue(object value)
			=> new LuaResult(CopyMode.None,
				value is ILuaValues values ? RawValues(values) : new[] { value });

		// Fresh, fixed-arity CLR outputs, including possible nested result lists.
		internal static LuaResult FromSlots(object[] values) => new LuaResult(CopyMode.None, values);

		internal object Raw(int index) => (uint)index < result.Length ? result[index] : null;
		internal static object[] RawValues(ILuaValues values)
			=> values is LuaResult r ? r.result : values.Values;

		internal static object GetObject(object v)
			=> v is LuaResult r ? r.Raw(0) : v is ILuaValues lv ? lv.Value : v;

		private static object[] CopyResult(object[] values)
		{
			// are there values
			if (values == null || values.Length == 0)
				return emptyArray;
			else if (values.Length == 1 && values[0] is ILuaValues lv) // Only on element, that is a result no copy necessary
				return RawValues(lv);
			else if (values[values.Length - 1] is ILuaValues lv2) // is the last result an an result -> concat the arrays
			{
				var l = RawValues(lv2);
				var n = new object[values.Length - 1 + l.Length];

				// copy the first values
				for (var i = 0; i < values.Length - 1; i++)
					n[i] = GetObject(values[i]);

				// enlarge from the last result
				for (var i = 0; i < l.Length; i++)
					n[i + values.Length - 1] = GetObject(l[i]);

				return n;
			}
			else
			{
				var n = new object[values.Length];

				for (var i = 0; i < values.Length; i++)
					n[i] = GetObject(values[i]);

				return n;
			}
		} // func CopyResult

		DynamicMetaObject IDynamicMetaObjectProvider.GetMetaObject(Expression parameter)
			=> new LuaResultMetaObject(parameter, this);

		#endregion

		#region -- ToXXXX -------------------------------------------------------------

		/// <summary></summary>
		/// <typeparam name="T"></typeparam>
		/// <param name="iIndex"></param>
		/// <param name="default"></param>
		/// <returns></returns>
		public T GetValueOrDefault<T>(int iIndex, T @default)
		{
			var v = this[iIndex];
			try
			{
				return (T)Lua.RtConvertValue(v, typeof(T));
			}
			catch
			{
				return @default;
			}
		} // func GetValueOrDefault

		/// <summary></summary>
		/// <param name="provider"></param>
		/// <returns></returns>
		public bool ToBoolean(IFormatProvider provider = null)
			=> Convert.ToBoolean(this[0], provider);

		/// <summary></summary>
		/// <param name="provider"></param>
		/// <returns></returns>
		public byte ToByte(IFormatProvider provider = null)
			=> Convert.ToByte(this[0], provider);

		/// <summary></summary>
		/// <param name="provider"></param>
		/// <returns></returns>
		public char ToChar(IFormatProvider provider = null)
			=> Convert.ToChar(this[0], provider);

		/// <summary></summary>
		/// <param name="provider"></param>
		/// <returns></returns>
		public DateTime ToDateTime(IFormatProvider provider = null)
			=> Convert.ToDateTime(this[0], provider);

		/// <summary></summary>
		/// <param name="provider"></param>
		/// <returns></returns>
		public decimal ToDecimal(IFormatProvider provider = null)
			=> Convert.ToDecimal(this[0], provider);

		/// <summary></summary>
		/// <param name="provider"></param>
		/// <returns></returns>
		public double ToDouble(IFormatProvider provider = null)
			=> Convert.ToDouble(this[0], provider);

		/// <summary></summary>
		/// <param name="provider"></param>
		/// <returns></returns>
		public short ToInt16(IFormatProvider provider = null)
			=> Convert.ToInt16(this[0], provider);

		/// <summary></summary>
		/// <param name="provider"></param>
		/// <returns></returns>
		public int ToInt32(IFormatProvider provider = null)
			=> Convert.ToInt32(this[0], provider);

		/// <summary></summary>
		/// <param name="provider"></param>
		/// <returns></returns>
		public long ToInt64(IFormatProvider provider = null)
			=> Convert.ToInt64(this[0], provider);

		/// <summary></summary>
		/// <param name="provider"></param>
		/// <returns></returns>
		public sbyte ToSByte(IFormatProvider provider = null)
			=> Convert.ToSByte(this[0], provider);

		/// <summary></summary>
		/// <param name="provider"></param>
		/// <returns></returns>
		public float ToSingle(IFormatProvider provider = null)
			=> Convert.ToSingle(this[0], provider);

		/// <summary></summary>
		/// <param name="provider"></param>
		/// <returns></returns>
		public string ToString(IFormatProvider provider = null)
			=> Convert.ToString(this[0], provider);

		/// <summary></summary>
		/// <param name="conversionType"></param>
		/// <param name="provider"></param>
		/// <returns></returns>
		public object ToType(Type conversionType, IFormatProvider provider = null)
			=> Convert.ChangeType(this[0], conversionType, provider);

		/// <summary></summary>
		/// <param name="provider"></param>
		/// <returns></returns>
		public ushort ToUInt16(IFormatProvider provider = null)
			=> Convert.ToUInt16(this[0], provider);

		/// <summary></summary>
		/// <param name="provider"></param>
		/// <returns></returns>
		public uint ToUInt32(IFormatProvider provider = null)
			=> Convert.ToUInt32(this[0], provider);

		/// <summary></summary>
		/// <param name="provider"></param>
		/// <returns></returns>
		public ulong ToUInt64(IFormatProvider provider = null)
			=> Convert.ToUInt64(this[0], provider);

		TypeCode IConvertible.GetTypeCode()
			=> TypeCode.Object;

		#endregion

		#region -- IEnumerable --------------------------------------------------------

		System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()
			=> Values.GetEnumerator();

		#endregion

		#region -- ICollection --------------------------------------------------------

		void System.Collections.ICollection.CopyTo(Array array, int index)
			=> Values.CopyTo(array, index);

		bool System.Collections.ICollection.IsSynchronized => false;
		object System.Collections.ICollection.SyncRoot => null;

		#endregion

		/// <summary>Return values.</summary>
		/// <param name="index"></param>
		/// <returns></returns>
		public object this[int index] => LuaInteger.ToClr(Raw(index));
		/// <summary>Return the result values as CLR objects.</summary>
		public object[] Values => HostValues();
		/// <summary>First value.</summary>
		public object Value => this[0];
		/// <summary>Get's the number of results.</summary>
		public int Count => result.Length;

		// At an object-returning CLR callback boundary, distinguish no results from one nil.
		internal static object ToCallbackObject(object value)
		{
			if (value is ILuaValues values)
			{
				var list = value as LuaResult ?? new LuaResult(values);
				if (list.Count != 1)
					return list;
				value = list[0];
			}
			return LuaEmit.CheckObject(value, null);
		}

		// -- Static --------------------------------------------------------------

#if NET451
		private static readonly object[] emptyArray = new object[0];
#else
		private static readonly object[] emptyArray = Array.Empty<object>();
#endif

		/// <summary></summary>
		/// <param name="r"></param>
		/// <returns></returns>
		public static implicit operator object[] (LuaResult r)
			=> r == null ? emptyArray : r.Values;

		/// <summary></summary>
		/// <param name="v"></param>
		/// <returns></returns>
		public static implicit operator LuaResult(object[] v)
			=> new LuaResult(v);

		/// <summary>Represents a empty result</summary>
		public static LuaResult Empty { get; } = new();
	} // struct LuaResult

#endregion
}
