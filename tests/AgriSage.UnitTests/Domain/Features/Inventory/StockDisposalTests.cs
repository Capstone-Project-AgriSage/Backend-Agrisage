using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Inventory;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;

namespace AgriSage.UnitTests.Domain.Features.Inventory;

public class StockDisposalTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 3, 0, 0, TimeSpan.Zero);
    private static StockMovement Pending() {
        var movement = new StockMovement(Guid.NewGuid(), "SM-20261206-0001", StockMovementType.AdjustmentOut,
            Now, Guid.NewGuid(), reasonCode: "DISPOSAL_EXPIRED");
        movement.AddPendingDisposal(Guid.NewGuid(), 6, 125000, 750000);
        return movement;
    }

    [Fact]
    public void Pending_disposal_has_no_posting_or_claimed_after_balance()
    {
        var movement = Pending();
        var line = Assert.Single(movement.Items);
        Assert.Equal(StockMovementStatus.Draft, movement.Status);
        Assert.Null(movement.PostedAt);
        Assert.Null(line.QuantityOnHandAfter);
        Assert.Null(line.TotalCostValueAfter);
        Assert.Throws<DomainException>(() => movement.Post(Guid.NewGuid(), Now));
    }
    [Fact]
    public void Confirmation_finalizes_current_cost_and_balance_and_cannot_post_twice()
    {
        var movement = Pending();
        var owner = Guid.NewGuid();
        movement.ConfirmDisposal(owner, Now.AddMinutes(5), new(-6, 130000, 780000, 4, 520000));
        var line = Assert.Single(movement.Items);
        Assert.Equal(StockMovementStatus.Posted, movement.Status);
        Assert.Equal(owner, movement.PostedBy);
        Assert.Equal(130000, line.UnitCostSnapshot);
        Assert.Equal(780000, line.TotalCostSnapshot);
        Assert.Equal(4, line.QuantityOnHandAfter);
        Assert.Equal(520000, line.TotalCostValueAfter);
        Assert.Throws<DomainException>(() => movement.ConfirmDisposal(owner, Now, new(-6, 1, 6, 0, 0)));
        Assert.Throws<DomainException>(movement.Cancel);
        Assert.Throws<DomainException>(() => movement.AddPendingDisposal(Guid.NewGuid(), 1, 1, 1));
    }
    [Fact]
    public void Confirmation_cannot_change_the_requested_quantity()
    {
        var movement = Pending();
        Assert.Throws<DomainException>(() => movement.ConfirmDisposal(Guid.NewGuid(), Now, new(-5, 125000, 625000, 1, 125000)));
        Assert.Equal(StockMovementStatus.Draft, movement.Status);
        Assert.Null(Assert.Single(movement.Items).QuantityOnHandAfter);
    }
    [Fact]
    public void Cancelled_disposal_cannot_be_confirmed()
    {
        var movement = Pending(); movement.Cancel();
        Assert.Equal(StockMovementStatus.Cancelled, movement.Status);
        Assert.Throws<DomainException>(() => movement.ConfirmDisposal(Guid.NewGuid(), Now, new(-6, 125000, 750000, 0, 0)));
    }
    [Fact]
    public void Disposal_is_single_lot_and_cannot_be_attached_to_an_unrelated_movement()
    {
        Assert.Throws<DomainException>(() => Pending().AddPendingDisposal(Guid.NewGuid(), 1, 1, 1));
        var normal = new StockMovement(Guid.NewGuid(), "SM-2", StockMovementType.AdjustmentOut, Now, Guid.NewGuid(), reasonCode: "OTHER");
        Assert.Throws<DomainException>(() => normal.AddPendingDisposal(Guid.NewGuid(), 1, 1, 1));
    }
}
