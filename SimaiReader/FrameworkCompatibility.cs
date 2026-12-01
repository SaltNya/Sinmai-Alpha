// APIs used by the shared grammar which the game's .NET Framework profile predates.
namespace System
{
    internal static class MathF
    {
        internal const float PI = (float)Math.PI;
        internal static float Abs(float value) => (float)Math.Abs(value);
        internal static float Acos(float value) => (float)Math.Acos(value);
        internal static float Ceiling(float value) => (float)Math.Ceiling(value);
        internal static float Cos(float value) => (float)Math.Cos(value);
        internal static float Floor(float value) => (float)Math.Floor(value);
        internal static float Round(float value) => (float)Math.Round(value);
        internal static float Sin(float value) => (float)Math.Sin(value);
        internal static float Sqrt(float value) => (float)Math.Sqrt(value);
        internal static float Atan2(float a, float b) => (float)Math.Atan2(a, b);
        internal static float Max(float a, float b) => (float)Math.Max(a, b);
        internal static float Min(float a, float b) => (float)Math.Min(a, b);
    }

    internal static class FrameworkExtensions
    {
        internal static IEnumerable<string> EnumerateLines(this string text)
        {
            using var reader = new StringReader(text);
            while (reader.ReadLine() is string line) yield return line;
        }

        internal static bool EndsWith(this string text, char value) => text.Length != 0 && text[text.Length - 1] == value;
        internal static IEnumerable<(int Index, T Item)> Index<T>(this IEnumerable<T> sequence) => sequence.Select((item, index) => (index, item));
        internal static IOrderedEnumerable<T> Order<T>(this IEnumerable<T> sequence) => sequence.OrderBy(item => item);
        internal static bool TryAdd<TKey,TValue>(this Dictionary<TKey,TValue> map, TKey key, TValue value)
        {
            if (map.ContainsKey(key)) return false;
            map.Add(key, value);
            return true;
        }
        internal static TValue GetValueOrDefault<TKey,TValue>(this Dictionary<TKey,TValue> map, TKey key, TValue fallback = default!)
            => map.TryGetValue(key, out var value) ? value : fallback;
        internal static bool Remove<TKey,TValue>(this Dictionary<TKey,TValue> map, TKey key, out TValue value)
            => map.TryGetValue(key, out value) && map.Remove(key);
        internal static void Deconstruct<TKey,TValue>(this KeyValuePair<TKey,TValue> item, out TKey key, out TValue value)
            => (key, value) = (item.Key, item.Value);
    }
}
