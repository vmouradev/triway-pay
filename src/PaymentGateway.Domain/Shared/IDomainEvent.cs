using System;
using System.Collections.Generic;
using System.Text;

namespace PaymentGateway.Domain.Shared
{
    public interface IDomainEvent
    {
        DateTimeOffset OcorridoEm { get; }
    }
}
