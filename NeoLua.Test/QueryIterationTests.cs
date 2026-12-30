using System;
using System.Collections;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
    [TestClass]
    public class QueryIterationTests
    {
        private sealed class ResultRows : ILuaRowEnumerable
        {
            public int Closes;
            IEnumerator IEnumerable.GetEnumerator() => throw new InvalidOperationException("Use the Lua cursor");

            public IEnumerator<LuaResult> GetLuaRows()
            {
                var result = new LuaResult(0, 0);
                try
                {
                    for (int i = 1; i <= 2; i++)
                    {
                        result.Values[0] = i;
                        result.Values[1] = i * 10;
                        yield return result;
                    }
                }
                finally
                {
                    Closes++;
                }
            }
        }

        [TestMethod]
        public void AReusableResultListSuppliesIndependentLocalsAndClosesOnReturn()
        {
            using var lua = new Lua();
            var run = lua.CreateLambda<Func<object, int>>("loop", """
                local first
                for a,b,extra in rows do
                    if extra ~= nil then return -1 end
                    if first then return first() + b end
                    first = function() return a end
                end
                return -2
                """, "rows");
            var rows = new ResultRows();
            Assert.AreEqual(21, run(rows));
            Assert.AreEqual(1, rows.Closes);
        }

        public readonly ref struct View(int number) : IBoxable
        {
            public int Value => number;
            public object Box() => number;
        }

        public readonly ref struct Row(int value)
        {
            public void Deconstruct(out View left, out View right)
            {
                left = new View(value);
                right = new View(value * 10);
            }

            public void Deconstruct(out View a, out View b, out View c, out View d, out View e, out View f)
            {
                Deconstruct(out a, out b);
                c = d = e = f = new View(2);
            }
        }

        public readonly ref struct UnboxableRow
        {
            public void Deconstruct(out NativeViewTests.View first, out NativeViewTests.View second)
            {
                first = second = default;
            }
        }

        public sealed class NoBox
        {
            public Cursor GetEnumerator() => new Cursor();

            public ref struct Cursor
            {
                public UnboxableRow Current => default;
                private bool done;
                public bool MoveNext()
                {
                    if (done) return false;
                    done = true;
                    return true;
                }
            }
        }

        [TestMethod]
        public void ADeconstructedViewWithoutABoxingContractCannotEscape()
        {
            using var lua = new Lua();
            var run = lua.CreateLambda<Func<NoBox, object>>("loop", "for a,b in rows do return b end", "rows");
            var error = Assert.Throws<LuaRuntimeException>(() => run(new NoBox()));
            StringAssert.Contains(error.Message, "Cannot convert the scoped view");
        }

        public sealed class Rows
        {
            public int Opens, Reads, Closes;
            public void Fail() => throw new InvalidOperationException("stop");
            public Cursor GetEnumerator() { Opens++; return new Cursor(this); }

            public ref struct Cursor(Rows rows)
            {
                private int index;
                public Row Current { get { rows.Reads++; return new Row(index); } }
                public bool MoveNext() => ++index <= 2;
                public void Dispose() => rows.Closes++;
            }
        }

        [TestMethod]
        [DataRow("local n = 0 for a,b in rows do n = n + a.Value + b.Value end return n", 33, 2)]
        [DataRow("for a,b in rows do return b.Value end", 10, 1)]
        [DataRow("for a,b in rows do break end return 1", 1, 1)]
        [DataRow("local t = {} for a,b in rows do t[1] = b end return t[1]", 20, 2)]
        [DataRow("for a,b,c,d,e,f in rows do return a.Value+b.Value+c.Value+d.Value+e.Value+f.Value end", 19, 1)]
        public void ReadsCurrentOnceAndCloses(string code, int expected, int reads)
        {
            using var lua = new Lua();
            var run = lua.CreateLambda<Func<Rows, int>>("loop", code, "rows");
            var rows = new Rows();
            Assert.AreEqual(expected, run(rows));
            Assert.AreEqual((1, reads, 1), (rows.Opens, rows.Reads, rows.Closes));
        }

        [TestMethod]
        public void ReleasesCursorOnError()
        {
            using var lua = new Lua();
            var run = lua.CreateLambda<Action<Rows>>("loop", "for a,b in rows do rows:Fail() end", "rows");
            var rows = new Rows();
            Assert.Throws<InvalidOperationException>(() => run(rows));
            Assert.AreEqual((1, 1, 1), (rows.Opens, rows.Reads, rows.Closes));
        }
    }
}
