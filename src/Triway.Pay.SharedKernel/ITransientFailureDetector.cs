namespace Triway.Pay.SharedKernel;

public interface ITransientFailureDetector
{
    bool IsTransient(Exception failure);
}
