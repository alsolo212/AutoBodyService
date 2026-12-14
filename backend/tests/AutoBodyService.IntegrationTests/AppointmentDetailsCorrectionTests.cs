using AutoBodyService.Application.Appointments;
using AutoBodyService.Domain.Appointments;

namespace AutoBodyService.IntegrationTests;

public sealed class AppointmentDetailsCorrectionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
    private static readonly CorrectAppointmentDetailsCommand Valid = new("New make", "New model", "1HGCM82633A123456", "TEST-42", "New problem", null, null);

    [Fact]
    public async Task RegisteredOrderCorrectsVehicleAndProblemWithoutChangingInspectionOrOwner()
    {
        var order = new Appointment(Guid.NewGuid(), "owner", Now.AddDays(1), null, "Old", "Car", "Old problem", Now);
        var store = new TestStore(order);
        var result = await new AdminAppointmentCommands(store).CorrectDetailsAsync(order.Id, 1, "admin", Valid, default);
        Assert.Equal(AdminAppointmentResult.Success, result);
        Assert.Equal(("New make", "New model", "1HGCM82633A123456", "TEST-42", "New problem"), (order.Make, order.Model, order.Vin, order.RegistrationNumber, order.ProblemDescription));
        Assert.Equal("owner", order.UserId); Assert.Equal(Now.AddDays(1), order.InspectionStartUtc);
        Assert.True(store.Mutation!.DetailsChanged);
    }

    [Fact]
    public async Task GuestOrderCorrectsContactsAndNormalizesPhone()
    {
        var order = Appointment.ForGuest(Guid.NewGuid(), "admin", "Old name", "+380000000001", Now.AddDays(1), null, "Old", "Car", "Old problem", Now);
        var store = new TestStore(order);
        var result = await new AdminAppointmentCommands(store).CorrectDetailsAsync(order.Id, 1, "admin", Valid with { CustomerName = " New name ", CustomerPhone = "050 123 45 67" }, default);
        Assert.Equal(AdminAppointmentResult.Success, result);
        Assert.Equal("New name", order.CustomerName); Assert.Equal("+380501234567", order.CustomerPhone);
        Assert.Equal(Now.AddDays(1), order.InspectionStartUtc);
    }

    [Fact]
    public async Task RegisteredOrderRejectsContactChangesAndLeavesAllFieldsUnchanged()
    {
        var order = new Appointment(Guid.NewGuid(), "owner", Now.AddDays(1), null, "Old", "Car", "Old problem", Now);
        var result = await new AdminAppointmentCommands(new TestStore(order)).CorrectDetailsAsync(order.Id, 1, "admin", Valid with { CustomerName = "Changed", CustomerPhone = "+380000000001" }, default);
        Assert.Equal(AdminAppointmentResult.Invalid, result); Assert.Equal("Old", order.Make); Assert.Null(order.Vin);
    }

    [Fact]
    public async Task InvalidVinAndGuestPhoneDoNotPartiallyChangeOrder()
    {
        var order = Appointment.ForGuest(Guid.NewGuid(), "admin", "Guest", "+380000000001", Now.AddDays(1), null, "Old", "Car", "Old problem", Now);
        var commands = new AdminAppointmentCommands(new TestStore(order));
        Assert.Equal(AdminAppointmentResult.Invalid, await commands.CorrectDetailsAsync(order.Id, 1, "admin", Valid with { Vin = "INVALID", CustomerName = "Guest", CustomerPhone = "+380000000001" }, default));
        Assert.Equal(AdminAppointmentResult.Invalid, await commands.CorrectDetailsAsync(order.Id, 1, "admin", Valid with { CustomerName = "Guest", CustomerPhone = "bad" }, default));
        Assert.Equal("Old", order.Make); Assert.Null(order.Vin); Assert.Equal("+380000000001", order.CustomerPhone);
    }

    [Fact]
    public async Task CancelledOrderAllowsCorrectionsWithoutChangingStatus()
    {
        var order = new Appointment(Guid.NewGuid(), "owner", Now.AddDays(1), null, "Old", "Car", "Old problem", Now);
        order.CancelByAdmin(true, "Reason");
        Assert.Equal(AdminAppointmentResult.Success, await new AdminAppointmentCommands(new TestStore(order)).CorrectDetailsAsync(order.Id, 1, "admin", Valid, default));
        Assert.Equal("New make", order.Make);
        Assert.Equal(AppointmentStatus.Cancelled, order.Status);
    }

    private sealed class TestStore(Appointment order) : IAdminAppointmentStore
    {
        public AdminAppointmentMutation? Mutation { get; private set; }
        public Task<AdminAppointmentResult> ExecuteAsync(Guid id, uint version, string actorId, Func<Appointment, DateTimeOffset, AdminAppointmentMutation> mutate, CancellationToken cancellationToken)
        {
            Mutation = mutate(order, Now); return Task.FromResult(Mutation.Result);
        }
    }
}
