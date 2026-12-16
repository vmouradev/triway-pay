using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class PaymentsDesignTimeFactory : IDesignTimeDbContextFactory<PaymentsDbContext>
{
    public PaymentsDbContext CreateDbContext(string[] args) => new(
        new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseNpgsql(postgres => postgres.SetPostgresVersion(17, 0))
            .Options);
}
