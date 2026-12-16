namespace Triway.Pay.Modules.Reconciliation.Domain;

public sealed class Result<T, TError> where T : notnull where TError : notnull
{
    private readonly T? value;
    private readonly TError? error;
    private readonly bool succeeded;

    private Result(T value)
    {
        this.value = value;
        succeeded = true;
    }

    private Result(TError error) => this.error = error;

    public static Result<T, TError> Success(T value) => new(value);
    public static Result<T, TError> Failure(TError error) => new(error);

    public T Value => succeeded ? value! : throw new InvalidOperationException();
    public TError Error => !succeeded ? error! : throw new InvalidOperationException();

    public TResult Switch<TResult>(Func<T, TResult> success, Func<TError, TResult> failure) =>
        succeeded switch
        {
            true => success(Value),
            false => failure(Error)
        };
}
