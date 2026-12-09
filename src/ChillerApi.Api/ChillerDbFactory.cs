using ChillerApi.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ChillerApi.Api;

public sealed class ChillerDbFactory : IDesignTimeDbContextFactory<ChillerDb>
{
    public ChillerDb CreateDbContext(string[] args)
    {
        var connection = Environment.GetEnvironmentVariable("ConnectionStrings__ChillerDb") ??
            "Server=lpc:.;Database=ChillerApi;Integrated Security=True;Encrypt=Optional";
        return new(new DbContextOptionsBuilder<ChillerDb>().UseSqlServer(connection).Options);
    }
}
