// Types the C# compiler looks up by name and .NET Framework 4.5 does not have. Later
// frameworks define some of them too. These copies are used on every version, so the
// program behaves the same everywhere. Public because the other projects need them.
#pragma warning disable CS0436

using System.Collections.Generic;

namespace System
{
    public struct ValueTuple<T1,T2> : IEquatable<ValueTuple<T1,T2>>
    {
        public T1 Item1;
        public T2 Item2;
        public ValueTuple(T1 item1,T2 item2) { Item1=item1; Item2=item2; }
        public bool Equals(ValueTuple<T1,T2> other)=>
            EqualityComparer<T1>.Default.Equals(Item1,other.Item1) && EqualityComparer<T2>.Default.Equals(Item2,other.Item2);
        public override bool Equals(object? other)=>other is ValueTuple<T1,T2> tuple && Equals(tuple);
        public override int GetHashCode()=>
            unchecked(EqualityComparer<T1>.Default.GetHashCode(Item1!)*31+EqualityComparer<T2>.Default.GetHashCode(Item2!));
    }

    public struct ValueTuple<T1,T2,T3> : IEquatable<ValueTuple<T1,T2,T3>>
    {
        public T1 Item1;
        public T2 Item2;
        public T3 Item3;
        public ValueTuple(T1 item1,T2 item2,T3 item3) { Item1=item1; Item2=item2; Item3=item3; }
        public bool Equals(ValueTuple<T1,T2,T3> other)=>
            EqualityComparer<T1>.Default.Equals(Item1,other.Item1) && EqualityComparer<T2>.Default.Equals(Item2,other.Item2) &&
            EqualityComparer<T3>.Default.Equals(Item3,other.Item3);
        public override bool Equals(object? other)=>other is ValueTuple<T1,T2,T3> tuple && Equals(tuple);
        public override int GetHashCode()=>
            unchecked((EqualityComparer<T1>.Default.GetHashCode(Item1!)*31+EqualityComparer<T2>.Default.GetHashCode(Item2!))*31+
                EqualityComparer<T3>.Default.GetHashCode(Item3!));
    }

    public readonly struct Index
    {
        private readonly int value;
        public Index(int value,bool fromEnd=false)=>this.value=fromEnd ? ~value : value;
        public static Index Start=>new(0);
        public static Index End=>new(0,true);
        public int GetOffset(int length)=>value<0 ? length+value+1 : value;
        public static implicit operator Index(int value)=>new(value);
    }

    public readonly struct Range
    {
        public Range(Index start,Index end) { Start=start; End=end; }
        public Index Start { get; }
        public Index End { get; }
        public static Range StartAt(Index start)=>new(start,Index.End);
        public static Range EndAt(Index end)=>new(Index.Start,end);
        public static Range All=>new(Index.Start,Index.End);
    }
}

namespace System.Runtime.CompilerServices
{
    public static class IsExternalInit { }

    [AttributeUsage(AttributeTargets.All)]
    public sealed class TupleElementNamesAttribute : Attribute
    {
        public TupleElementNamesAttribute(string?[] names)=>TransformNames=names;
        public IList<string?> TransformNames { get; }
    }

    [AttributeUsage(AttributeTargets.All)]
    public sealed class RequiredMemberAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.All,AllowMultiple=true)]
    public sealed class CompilerFeatureRequiredAttribute : Attribute
    {
        public CompilerFeatureRequiredAttribute(string name)=>FeatureName=name;
        public string FeatureName { get; }
        public bool IsOptional { get; init; }
    }
}
