using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Orders.Entities;
using AgriSage.Domain.Features.Returns.Entities;
using AgriSage.Domain.Features.Returns.Enums;
using static AgriSage.UnitTests.Domain.Features.Orders.OrderTestData;

namespace AgriSage.UnitTests.Domain.Features.Returns;

// Return pickup by delivery staff (DATABASE_DESIGN §35.28): the receive step has two ways, a pickup moves no stock or money,
// and RECEIVED still means the goods are at the store.
public class SalesReturnPickupTests
{
    private static readonly Guid Driver = Guid.NewGuid();
    private static readonly Guid OtherDriver = Guid.NewGuid();
    private static readonly ReturnPickupContact Contact = new("Nguyễn Văn Hùng", "0918234567", "Ấp 1", "Xã A", null, "Cần Thơ");
    private readonly Order _order;
    private readonly OrderItem _item;

    public SalesReturnPickupTests()
    {
        (_order, _item) = CreateConfirmedOrderWithItem();
        _order.RecordFulfillment(_item.Id, BaseQuantity, StaffId, Now);
    }

    private SalesReturn Approved()
    {
        var r = new SalesReturn(_order, "RT-0001", StaffId, Now);
        r.AddItem(_order, _item, 3, 0, Guid.NewGuid(), "QUALITY_ISSUE", originalStockMovementItemId: Guid.NewGuid(),
            originalCogsUnitCost: 15_000m);
        r.Approve(StaffId, Now);
        return r;
    }

    [Fact]
    public void A_staff_return_is_brought_by_the_customer_and_a_farmer_request_is_collected()
    {
        var staff = new SalesReturn(_order, "RT-0001", StaffId, Now);
        Assert.Equal(ReturnReceiveMethod.CustomerDropOff, staff.ReceiveMethod);

        var farmer = new SalesReturn(_order, "RT-0002", StaffId, Now);
        var address = Guid.NewGuid();
        farmer.RequestStorePickup(address);
        Assert.Equal(ReturnReceiveMethod.StorePickup, farmer.ReceiveMethod);
        Assert.Equal(address, farmer.PickupAddressId);
    }

    [Fact]
    public void A_pickup_is_assigned_only_once_the_return_is_approved_and_only_one_is_open()
    {
        var requested = new SalesReturn(_order, "RT-0001", StaffId, Now);
        Assert.Throws<DomainException>(() => requested.AssignPickup(Driver, Contact, null, null, StaffId));

        var r = Approved();
        var pickup = r.AssignPickup(Driver, Contact, Now.AddHours(2), "Gọi trước", StaffId);
        Assert.Equal(ReturnPickupStatus.Assigned, pickup.Status);
        Assert.Equal(ReturnReceiveMethod.StorePickup, r.ReceiveMethod);
        Assert.Same(pickup, r.OpenPickup);
        Assert.Throws<DomainException>(() => r.AssignPickup(OtherDriver, Contact, null, null, StaffId));
    }

    [Fact]
    public void Staff_receive_only_after_the_driver_collected_the_goods()
    {
        var r = Approved();
        var pickup = r.AssignPickup(Driver, Contact, null, null, StaffId);
        Assert.Throws<DomainException>(() => r.MarkReceived(StaffId, Now));

        r.CompletePickup(pickup.Id, Now, "https://storage.test/delivery-proofs/a.jpg");
        Assert.Equal(ReturnPickupStatus.PickedUp, pickup.Status);
        Assert.Equal(SalesReturnStatus.Approved, r.Status);
        r.MarkReceived(StaffId, Now);
        Assert.Equal(SalesReturnStatus.Received, r.Status);
    }

    [Fact]
    public void A_picked_up_pickup_needs_a_photo_and_cannot_change_afterwards()
    {
        var r = Approved();
        var pickup = r.AssignPickup(Driver, Contact, null, null, StaffId);
        Assert.Throws<DomainException>(() => r.CompletePickup(pickup.Id, Now, " "));
        r.CompletePickup(pickup.Id, Now, "https://storage.test/delivery-proofs/a.jpg");

        Assert.Throws<DomainException>(() => r.FailPickup(pickup.Id, Now, "Vắng nhà"));
        Assert.Throws<DomainException>(() => r.CancelPickup(StaffId, Now, "Đổi ý"));
        // The driver holds the goods: no switch to drop-off and no cancellation until they are received.
        Assert.Throws<DomainException>(() => r.ChangeReceiveMethod(ReturnReceiveMethod.CustomerDropOff, StaffId, Now, "x"));
        Assert.Throws<DomainException>(() => r.Cancel(StaffId, Now, "Khách đổi ý"));
    }

    [Fact]
    public void A_failed_pickup_stays_as_history_and_another_driver_can_be_sent()
    {
        var r = Approved();
        var first = r.AssignPickup(Driver, Contact, null, null, StaffId);
        r.FailPickup(first.Id, Now, "Khách vắng nhà");
        Assert.Equal(ReturnPickupStatus.Failed, first.Status);
        Assert.Equal("Khách vắng nhà", first.FailureReason);
        Assert.Null(r.OpenPickup);

        var second = r.AssignPickup(OtherDriver, Contact, null, null, StaffId);
        Assert.Equal(2, r.Pickups.Count);
        Assert.Same(second, r.OpenPickup);
    }

    [Fact]
    public void Changing_the_driver_cancels_the_old_pickup_and_the_same_driver_is_updated_in_place()
    {
        var r = Approved();
        var pickup = r.AssignPickup(Driver, Contact, null, null, StaffId);

        var (same, none) = r.ChangePickup(Driver, Contact with { AddressLine = "Ấp 2" }, Now.AddDays(1), null, StaffId, Now, "x");
        Assert.Same(pickup, same);
        Assert.Null(none);
        Assert.Equal("Ấp 2", pickup.AddressLine);

        var (current, cancelled) = r.ChangePickup(OtherDriver, Contact, null, null, StaffId, Now, "Đổi nhân viên đi lấy hàng.");
        Assert.Same(pickup, cancelled);
        Assert.Equal(ReturnPickupStatus.Cancelled, pickup.Status);
        Assert.Equal(OtherDriver, current.AssignedToMemberId);
        Assert.Same(current, r.OpenPickup);
    }

    [Fact]
    public void Switching_to_the_customer_bringing_the_goods_calls_the_driver_off()
    {
        var r = Approved();
        var pickup = r.AssignPickup(Driver, Contact, null, null, StaffId);

        var cancelled = r.ChangeReceiveMethod(ReturnReceiveMethod.CustomerDropOff, StaffId, Now, "Khách tự mang hàng đến cửa hàng.");
        Assert.Same(pickup, cancelled);
        Assert.Equal(ReturnPickupStatus.Cancelled, pickup.Status);
        Assert.Equal(ReturnReceiveMethod.CustomerDropOff, r.ReceiveMethod);
        r.MarkReceived(StaffId, Now);
        Assert.Equal(SalesReturnStatus.Received, r.Status);
    }

    [Fact]
    public void Cancelling_the_return_cancels_a_driver_still_on_the_way()
    {
        var r = Approved();
        var pickup = r.AssignPickup(Driver, Contact, null, null, StaffId);
        r.Cancel(StaffId, Now, "Khách đổi ý");
        Assert.Equal(SalesReturnStatus.Cancelled, r.Status);
        Assert.Equal(ReturnPickupStatus.Cancelled, pickup.Status);
        Assert.Equal("Khách đổi ý", pickup.CancelReason);
    }

    [Fact]
    public void Contact_fields_are_required_and_trimmed()
    {
        var r = Approved();
        Assert.Throws<DomainException>(() => r.AssignPickup(Driver, Contact with { Phone = " " }, null, null, StaffId));
        Assert.Throws<DomainException>(() => r.AssignPickup(Guid.Empty, Contact, null, null, StaffId));
        var pickup = r.AssignPickup(Driver, Contact with { Name = "  Hùng  ", Ward = " " }, null, "  ", StaffId);
        Assert.Equal("Hùng", pickup.ContactName);
        Assert.Null(pickup.Ward);
        Assert.Null(pickup.Note);
    }
}
