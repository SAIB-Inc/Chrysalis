// Contains code adapted from Blaze (Apache-2.0); changed for Chrysalis. See THIRD-PARTY-NOTICES.md.
namespace Chrysalis.Plutus.Types;

/// <summary>
/// Type annotation for UPLC constants. Used during Flat encoding/decoding
/// to describe the type of a constant value (including nested list/pair/array types).
/// Two types are equal, and hash alike, when they have the same shape at any depth.
/// </summary>
public abstract record ConstantType
{
    public static readonly ConstantType PlutusInteger = new IntegerType();
    public static readonly ConstantType PlutusByteString = new ByteStringType();
    public static readonly ConstantType PlutusText = new StringType();
    public static readonly ConstantType PlutusUnit = new UnitType();
    public static readonly ConstantType PlutusBool = new BoolType();
    public static readonly ConstantType PlutusData = new DataType();
    public static readonly ConstantType Bls12381G1Element = new Bls12381G1Type();
    public static readonly ConstantType Bls12381G2Element = new Bls12381G2Type();
    public static readonly ConstantType Bls12381MlResult = new Bls12381MlResultType();
    public static readonly ConstantType PlutusValue = new PlutusValueType();

    // Iterative, as the Flat type reader is: no type nesting depth can overflow the stack.
    private protected static bool ContentEquals(ConstantType a, ConstantType? b)
    {
        PooledStack<(ConstantType A, ConstantType B)> pending = default;
        bool rented = false;
        try
        {
            ConstantType left = a;
            ConstantType? right = b;
            while (true)
            {
                if (!ReferenceEquals(left, right))
                {
                    if (right is null || left.GetType() != right.GetType())
                    {
                        return false;
                    }

                    switch (left)
                    {
                        case ListType list:
                            left = list.Element;
                            right = ((ListType)right).Element;
                            continue;
                        case ArrayType array:
                            left = array.Element;
                            right = ((ArrayType)right).Element;
                            continue;
                        case PairType pair:
                            PairType other = (PairType)right;
                            if (!ReferenceEquals(pair.Second, other.Second))
                            {
                                if (!rented)
                                {
                                    pending = new(4);
                                    rented = true;
                                }

                                pending.Push((pair.Second, other.Second));
                            }

                            left = pair.First;
                            right = other.First;
                            continue;
                        default:
                            if (!left.Equals(right))
                            {
                                return false;
                            }

                            break;
                    }
                }

                if (pending.Count == 0)
                {
                    return true;
                }

                (left, right) = pending.Pop();
            }
        }
        finally
        {
            pending.Dispose();
        }
    }

    // Iterative, in the walk order of ContentEquals, so that equal types hash alike at any depth.
    private protected static int ContentHash(ConstantType type)
    {
        HashCode hash = new();
        PooledStack<ConstantType> pending = default;
        bool rented = false;
        try
        {
            ConstantType current = type;
            while (true)
            {
                hash.Add(current.GetType());
                switch (current)
                {
                    case ListType list:
                        current = list.Element;
                        continue;
                    case ArrayType array:
                        current = array.Element;
                        continue;
                    case PairType pair:
                        if (!rented)
                        {
                            pending = new(4);
                            rented = true;
                        }

                        pending.Push(pair.Second);
                        current = pair.First;
                        continue;
                    default:
                        break;
                }

                if (pending.Count == 0)
                {
                    return hash.ToHashCode();
                }

                current = pending.Pop();
            }
        }
        finally
        {
            pending.Dispose();
        }
    }
}

public sealed record IntegerType : ConstantType;
public sealed record ByteStringType : ConstantType;
public sealed record StringType : ConstantType;
public sealed record UnitType : ConstantType;
public sealed record BoolType : ConstantType;
public sealed record DataType : ConstantType;
public sealed record Bls12381G1Type : ConstantType;
public sealed record Bls12381G2Type : ConstantType;
public sealed record Bls12381MlResultType : ConstantType;
public sealed record PlutusValueType : ConstantType;

public sealed record ListType(ConstantType Element) : ConstantType
{
    public bool Equals(ListType? other) => ContentEquals(this, other);

    public override int GetHashCode() => ContentHash(this);
}

public sealed record ArrayType(ConstantType Element) : ConstantType
{
    public bool Equals(ArrayType? other) => ContentEquals(this, other);

    public override int GetHashCode() => ContentHash(this);
}

public sealed record PairType(ConstantType First, ConstantType Second) : ConstantType
{
    public bool Equals(PairType? other) => ContentEquals(this, other);

    public override int GetHashCode() => ContentHash(this);
}
