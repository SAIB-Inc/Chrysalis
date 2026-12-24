namespace Chrysalis.Codec.Serialization;

/// <summary>
/// Decides whether a value is acceptable: when <c>Validate</c> returns <see langword="false"/>, <c>Read</c> and <c>Write</c> throw <see cref="CborValidationException"/>.
/// </summary>
/// <remarks>
/// On a map record read with pairs it has no member for, <c>with</c> writes the record again at each assignment, so the validator also
/// sees the value between two assignments; build such a value with <c>Create</c>, which leaves those pairs out, or assign members in an
/// order that stays valid.
/// </remarks>
public interface ICborValidator<T>
{
    bool Validate(T input);
}
