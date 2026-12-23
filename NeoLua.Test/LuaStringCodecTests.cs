using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaStringCodecTests
	{
		// The signed test assembly has no access to internal types.
		private static T Bind<T>(string name) where T : Delegate
		{
			var codec = typeof(Lua).Assembly.GetType("Neo.IronLua.LuaString", throwOnError: true);
			var signature = Array.ConvertAll(typeof(T).GetMethod("Invoke").GetParameters(), p => p.ParameterType);
			return codec.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static, signature).CreateDelegate<T>();
		}

		private static readonly Func<byte, char> EscapeByte = Bind<Func<byte, char>>("EscapeByte");
		private static readonly Func<ReadOnlySpan<byte>, string> Decode = Bind<Func<ReadOnlySpan<byte>, string>>("Decode");
		private static readonly Func<string, ReadOnlySpan<byte>> Bytes = Bind<Func<string, ReadOnlySpan<byte>>>("Bytes");
		private static readonly Func<string, ReadOnlyMemory<byte>> Memory = Bind<Func<string, ReadOnlyMemory<byte>>>("Memory");
		private static readonly Func<string, int> Length = Bind<Func<string, int>>("Length");
		private static readonly Func<string, string, string> Concat = Bind<Func<string, string, string>>("Concat");
		private static readonly Func<string[], string> Join = Bind<Func<string[], string>>("Concat");
		private static readonly Func<string, string> Canonicalize = Bind<Func<string, string>>("Canonicalize");
		private static readonly Func<string, string, int> Compare = Bind<Func<string, string, int>>("Compare");

		[TestMethod]
		public void MatchesPythonSurrogateEscape()
		{
			// CPython 3.12: bytes.fromhex(hex).decode('utf-8', 'surrogateescape')
			var vectors = new (string Hex, string Text)[]
			{
				("", ""),
				("00feff", "\0\udcfe\udcff"),
				("80c0afc181eda080", "\udc80\udcc0\udcaf\udcc1\udc81\udced\udca0\udc80"),
				("e228a1e282", "\udce2(\udca1\udce2\udc82"),
				("c3f09f988080", "\udcc3\U0001f600\udc80"),
				("f0908280f09083bfeeb080", "\U00010080\U000100ff\uec00"),
				("f4908080f48fbfbf", "\udcf4\udc90\udc80\udc80\U0010ffff"),
				("f09f98c3a9", "\udcf0\udc9f\udc98é"),
				("e08080f0808080", "\udce0\udc80\udc80\udcf0\udc80\udc80\udc80"),
				("f5808080efbfbd", "\udcf5\udc80\udc80\udc80\ufffd")
			};
			foreach (var (hex, text) in vectors)
			{
				var bytes = Convert.FromHexString(hex);
				Assert.AreEqual(text, Decode(bytes), hex);
				Assert.AreEqual(bytes.Length, Length(text), hex);
				Assert.IsTrue(bytes.AsSpan().SequenceEqual(Bytes(text)), hex);
			}
		}

		[TestMethod]
		public void EverySingleByteRoundTrips()
		{
			for (var i = 0; i <= 255; i++)
			{
				var bytes = new[] { (byte)i };
				var text = Decode(bytes);
				Assert.AreEqual(new string((char)(i < 128 ? i : i + 0xdc00), 1), text);
				Assert.AreEqual(text[0], EscapeByte((byte)i));
				Assert.IsTrue(Bytes(text).SequenceEqual(bytes));
			}
		}

		[TestMethod]
		public void RejectsUnrepresentableSurrogates()
		{
			foreach (var text in new[] { "\udc00", "x\udc7f", "\udd00", "\udfff", "\ud800", "\udbff!" })
			{
				Assert.ThrowsExactly<EncoderFallbackException>(() => Length(text));
				Assert.ThrowsExactly<EncoderFallbackException>(() => Bytes(text));
			}
		}

		[TestMethod]
		public void RepairsSplitScalarsAcrossEmptyAndMultipleOperands()
		{
			var parts = new[] { ">\udcf0", "", "\udc9f", "\udc98", "\udc80\udcc3", "\udca9<" };
			var text = "";
			foreach (var part in parts)
				text = Concat(text, part);
			Assert.AreEqual(">😀é<", text);
			Assert.AreEqual(text, Join(parts));
			Assert.AreEqual(text, Canonicalize(string.Concat(parts)));
			Assert.AreEqual("😀", Concat("\udcf0", "\udc9f\udc98\udc80"));
			Assert.AreEqual("\U000100c3\udca9", Concat("\U000100c3", "\udca9"));
			Assert.AreEqual("\udced\udca0\udc80", Concat("\udced", "\udca0\udc80"));
			var original = new string("\U000100c3\udca9".AsSpan());
			Assert.AreSame(original, Canonicalize(original));
			Assert.AreSame(original, Concat(original, ""));
		}

		[TestMethod]
		public void OrdersByUnsignedBytes()
		{
			Assert.IsTrue(Compare("\U00010000", "\ue000") > 0);
			Assert.IsTrue(Compare("\udcff", "\ufffd") > 0);
			Assert.IsTrue(Compare("a\0", "a") > 0);
			Assert.AreEqual(0, Compare("\udcc3\udca9", "é"));
		}

		[TestMethod]
		public void ReusesStorageOnlyForTheSameInstanceAndBoundsRetention()
		{
			var first = new string('é', 500);
			var view = Memory(first);
			Assert.IsTrue(view.Equals(Memory(first)));
			Assert.IsFalse(view.Equals(Memory(new string('é', 500))));
			var large = new string('é', 1024 * 1024);
			Assert.AreEqual(2097152, Length(large));
			Assert.IsTrue(Memory(large).Equals(Memory(large)));

			// Live keys must not keep pushing the cache over its byte budget.
			var views = new ReadOnlyMemory<byte>[20];
			var texts = new string[views.Length];
			for (int i = 0; i < views.Length; i++)
			{
				texts[i] = new string('é', 1024 * 1024);
				views[i] = Memory(texts[i]);
			}
			Assert.IsFalse(views[0].Equals(Memory(texts[0])));
			Assert.IsTrue(views[0].Span.SequenceEqual(Bytes(texts[0])));
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static (WeakReference Key, WeakReference View) CacheTemporary()
		{
			var text = new string('a', 100);
			System.Runtime.InteropServices.MemoryMarshal.TryGetArray(Memory(text), out var buffer);
			return (new WeakReference(text), new WeakReference(buffer.Array));
		}

		[TestMethod]
		public void CacheDoesNotRootStrings()
		{
			var references = CacheTemporary();
			GC.Collect();
			Assert.IsFalse(references.Key.IsAlive);
			Assert.IsFalse(references.View.IsAlive);
		}

		[TestMethod]
		public void ViewsSurviveConcurrentCachePressure()
		{
			var texts = new string[20000];
			var views = new ReadOnlyMemory<byte>[texts.Length];
			for (var i = 0; i < texts.Length; i++)
				texts[i] = $"é{i}\udcff";
			Parallel.For(0, texts.Length, i =>
			{
				views[i] = Memory(texts[i]);
				Assert.AreEqual(4, Length(texts[0]));
				Assert.AreEqual("C3A930FF", Convert.ToHexString(Bytes(texts[0])));
			});
			var evicted = false;
			for (var i = 0; i < texts.Length; i++)
			{
				Assert.AreEqual(texts[i], Decode(views[i].Span));
				var current = Memory(texts[i]);
				evicted |= !current.Equals(views[i]);
				Assert.IsTrue(current.Span.SequenceEqual(views[i].Span));
			}
			Assert.IsTrue(evicted);
		}
	}
}
