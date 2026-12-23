using Azure.Messaging.ServiceBus;
using Starter.Messaging;
using Starter.Messaging.ServiceBus;

namespace Starter.Modules.Tests;

public sealed class ServiceBusTransportTests
{
    [Theory]
    [InlineData(ServiceBusFailureReason.ServiceCommunicationProblem)]
    [InlineData(ServiceBusFailureReason.MessagingEntityNotFound)]
    [InlineData(ServiceBusFailureReason.QuotaExceeded)]
    public async Task A_problem_with_the_broker_is_not_blamed_on_the_message(ServiceBusFailureReason reason) =>
        await Assert.ThrowsAsync<TransportUnavailableException>(() => SendAsync(new ServiceBusException("Failed", reason)));

    [Fact]
    public async Task A_wrong_key_is_not_blamed_on_the_message() =>
        await Assert.ThrowsAsync<TransportUnavailableException>(() => SendAsync(new UnauthorizedAccessException()));

    [Fact]
    public async Task A_message_that_is_too_large_counts_as_a_failed_attempt() =>
        await Assert.ThrowsAsync<ServiceBusException>(() => SendAsync(new ServiceBusException("Failed", ServiceBusFailureReason.MessageSizeExceeded)));

    private static Task SendAsync(Exception exception) =>
        new ServiceBusTransport(new FailingSender(exception)).SendAsync(
            new OutgoingMessage(Guid.NewGuid(), "work-item-assigned.v1", "{}", null), TestContext.Current.CancellationToken);

    private sealed class FailingSender(Exception exception) : ServiceBusSender
    {
        public override Task SendMessageAsync(ServiceBusMessage message, CancellationToken cancellationToken = default) => Task.FromException(exception);
    }
}
