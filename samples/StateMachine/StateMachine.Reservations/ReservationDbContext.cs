using FxLink.EntityFramework.Extensions;
using Microsoft.EntityFrameworkCore;

namespace StateMachine.Reservations;

public sealed class ReservationDbContext(DbContextOptions<ReservationDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddStateMachineInstance<ReservationInstance>();
        base.OnModelCreating(modelBuilder);
    }
}
