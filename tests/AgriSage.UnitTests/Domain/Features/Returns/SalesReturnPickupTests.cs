using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Orders;
using AgriSage.Domain.Features.Orders.Entities;
using AgriSage.Domain.Features.Returns.Entities;
using AgriSage.Domain.Features.Returns.Enums;
using static AgriSage.UnitTests.Domain.Features.Orders.OrderTestData;

namespace AgriSage.UnitTests.Domain.Features.Returns;

// Pickup attempts (DATABASE_DESIGN §35.28) on top of the collection method (ReturnCollection): every attempt is kept,
// a pickup moves no stock or money, and RECEIVED still means the goods are at the store.
public class SalesReturnPickupTests
{
    private static readonly Guid Driver = Guid.NewGuid();
    private static readonly Guid OtherDriver = Guid.NewGuid();
    private static readonly DeliveryAddress Farm = new("Nguyễn Văn Hùng", "0918234567", "Ấp 1", "Cần Thơ", "Xã A");
    private readonly Order _order;
    private readonly OrderItem _item;

    public SalesReturnPickupTests()
    {
        (_order, _item) = CreateConfirmedOrderWithItem();
        _order.RecordFulfillment(_item.Id, BaseQuantity, StaffId, Now);
    }

    private SalesReturn Requested(bool pickup = true)
    {
        var r = new SalesReturn(_order, "RT-0001", StaffId, Now);
        r.AddItem(_order, _item, 3, 0, Guid.NewGuid(), "QUALITY_ISSUE", originalStockMovementItemId: Guid.NewGuid(),
            originalCogsUnitCost: 15_000m);
        if (pickup) r.RequestStaffPickup(Farm);
        return r;
    }

    private SalesReturn Approved(bool pickup = true)
    {
        var r = Requested(pickup);
        r.Approve(StaffId, Now);
        return r;
    }

    [Fact]
    public void An_attempt_is_assigned_only_once_approved_and_names_the_current_staff_member()
    {
        Assert.Throws<DomainException>(() => Requested().AssignPickup(Driver, StaffId, Now));
        Assert.Throws<DomainException>(() => Approved(pickup: false).AssignPickup(Driver, StaffId, Now));

        var r = Approved();
        var (pickup, cancelled) = r.AssignPickup(Driver, StaffId, Now, Now.AddHours(2), "Gọi trước");
        Assert.Null(cancelled);
        Assert.Equal(ReturnPickupStatus.Assigned, pickup.Status);
        Assert.Equal(Now.AddHours(2), pickup.ScheduledAt);
        Assert.Equal("Gọi trước", pickup.Note);
        Assert.Same(pickup, r.OpenPickup);
        Assert.Equal(Driver, r.PickupAssignedStoreMemberId);
    }

    [Fact]
    public void The_same_staff_member_only_moves_the_appointment_another_one_replaces_the_attempt()
    {
        var r = Approved();
        var (first, _) = r.AssignPickup(Driver, StaffId, Now, Now.AddHours(1));
        var (same, none) = r.AssignPickup(Driver, StaffId, Now.AddMinutes(5), Now.AddHours(3), "Chiều");
        Assert.Same(first, same);
        Assert.Null(none);
        Assert.Equal(Now.AddHours(3), first.ScheduledAt);
        Assert.Single(r.Pickups);

        var (second, cancelled) = r.AssignPickup(OtherDriver, StaffId, Now.AddMinutes(10), null, null, "Đổi người");
        Assert.Same(first, cancelled);
        Assert.Equal(ReturnPickupStatus.Cancelled, first.Status);
        Assert.Equal("Đổi người", first.CancelReason);
        Assert.Equal(OtherDriver, second.AssignedToMemberId);
        Assert.Equal(OtherDriver, r.PickupAssignedStoreMemberId);
        Assert.Equal(2, r.Pickups.Count);
    }

    [Fact]
    public void A_failed_attempt_stays_as_history_and_the_store_sends_someone_again()
    {
        var r = Approved();
        var (first, _) = r.AssignPickup(Driver, StaffId, Now);
        r.FailPickup(first.Id, Now.AddHours(1), "  Không có ai ở nhà  ");
        Assert.Equal(ReturnPickupStatus.Failed, first.Status);
        Assert.Equal("Không có ai ở nhà", first.FailureReason);
        Assert.Null(r.OpenPickup);
        Assert.Null(r.PickupAssignedStoreMemberId);
        Assert.Null(r.PickupAssignedAt);

        var (second, _) = r.AssignPickup(Driver, StaffId, Now.AddHours(2));
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(2, r.Pickups.Count);
        Assert.Throws<DomainException>(() => r.FailPickup(first.Id, Now, "again"));
    }

    [Fact]
    public void Receiving_a_staff_pickup_needs_the_goods_collected_with_a_photo()
    {
        var r = Approved();
        Assert.Throws<DomainException>(() => r.MarkReceived(StaffId, Now));
        var (pickup, _) = r.AssignPickup(Driver, StaffId, Now);
        Assert.Throws<DomainException>(() => r.MarkReceived(StaffId, Now));
        Assert.ThrowsAny<Exception>(() => r.CompletePickup(pickup.Id, Now, " "));

        r.CompletePickup(pickup.Id, Now.AddHours(1), " https://storage.test/p.jpg ");
        Assert.Equal(ReturnPickupStatus.PickedUp, pickup.Status);
        Assert.Equal("https://storage.test/p.jpg", pickup.ProofImageUrl);
        Assert.Equal(Driver, r.PickupAssignedStoreMemberId);
        Assert.Throws<DomainException>(() => r.AssignPickup(OtherDriver, StaffId, Now));
        Assert.Throws<DomainException>(() => r.CancelPickup(StaffId, Now, "x"));

        r.MarkReceived(StaffId, Now.AddHours(2));
        Assert.Equal(SalesReturnStatus.Received, r.Status);
        Assert.Equal(ReturnPickupStatus.PickedUp, pickup.Status);
    }

    [Fact]
    public void A_drop_off_is_received_without_any_attempt()
    {
        var r = Approved(pickup: false);
        r.MarkReceived(StaffId, Now);
        Assert.Equal(SalesReturnStatus.Received, r.Status);
    }

    [Fact]
    public void Cancelling_the_return_calls_off_a_staff_member_on_the_way_but_not_one_holding_the_goods()
    {
        var r = Approved();
        var (pickup, _) = r.AssignPickup(Driver, StaffId, Now);
        var calledOff = r.Cancel(StaffId, Now, "Đổi ý");
        Assert.Same(pickup, calledOff);
        Assert.Equal(ReturnPickupStatus.Cancelled, pickup.Status);
        Assert.Equal("Đổi ý", pickup.CancelReason);
        Assert.Null(r.PickupAssignedStoreMemberId);

        var held = Approved();
        var (collected, _) = held.AssignPickup(Driver, StaffId, Now);
        held.CompletePickup(collected.Id, Now, "https://storage.test/p.jpg");
        Assert.Throws<DomainException>(() => held.Cancel(StaffId, Now, "Đổi ý"));
        Assert.Null(Requested().Cancel(StaffId, Now, "x"));
    }

    [Fact]
    public void The_store_cancels_an_assigned_attempt()
    {
        var r = Approved();
        Assert.Throws<DomainException>(() => r.CancelPickup(StaffId, Now, "x"));
        var (pickup, _) = r.AssignPickup(Driver, StaffId, Now);
        Assert.Same(pickup, r.CancelPickup(StaffId, Now, "Hẹn lại sau"));
        Assert.Equal(ReturnPickupStatus.Cancelled, pickup.Status);
        Assert.Null(r.OpenPickup);
        Assert.Null(r.PickupAssignedStoreMemberId);
    }

    [Fact]
    public void Staff_switch_between_drop_off_and_pickup_but_not_once_the_goods_are_held()
    {
        var r = Approved();
        var (pickup, _) = r.AssignPickup(Driver, StaffId, Now);
        Assert.Same(pickup, r.ChangeToDropOff(StaffId, Now, "Khách tự mang đến"));
        Assert.Equal(SalesReturn.StoreDropOff, r.CollectionMethod);
        Assert.Equal(ReturnPickupStatus.Cancelled, pickup.Status);
        Assert.Null(r.PickupAddressLine);
        Assert.Null(r.PickupAssignedStoreMemberId);
        Assert.Throws<DomainException>(() => r.ChangeToDropOff(StaffId, Now, "x"));

        r.ChangeToStaffPickup(Farm with { AddressLine = "Ấp 2" });
        Assert.Equal(SalesReturn.StaffPickup, r.CollectionMethod);
        Assert.Equal("Ấp 2", r.PickupAddressLine);
        Assert.Throws<DomainException>(() => r.ChangeToStaffPickup(Farm));

        var (collected, _) = r.AssignPickup(Driver, StaffId, Now);
        r.CompletePickup(collected.Id, Now, "https://storage.test/p.jpg");
        Assert.Throws<DomainException>(() => r.ChangeToDropOff(StaffId, Now, "x"));

        var requested = Requested(pickup: false);
        requested.ChangeToStaffPickup(Farm);
        Assert.Equal(SalesReturn.StaffPickup, requested.CollectionMethod);
    }

    [Fact]
    public void Texts_are_trimmed_and_limited()
    {
        var r = Approved();
        var (pickup, _) = r.AssignPickup(Driver, StaffId, Now, null, "   ");
        Assert.Null(pickup.Note);
        Assert.Throws<DomainException>(() => r.AssignPickup(Driver, StaffId, Now, null, new string('x', 1001)));
        Assert.Throws<DomainException>(() => r.FailPickup(pickup.Id, Now, new string('x', 1001)));
        r.FailPickup(pickup.Id, Now, new string('x', 1000));
    }
}
