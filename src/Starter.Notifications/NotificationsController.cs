using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Starter.ServiceDefaults;

namespace Starter.Notifications;

[Route("api/v{version:apiVersion}/notifications")]
public sealed class NotificationsController(NotificationService notifications) : ApiControllerBase
{
    [HttpGet]
    public Task<NotificationListDto> Recent(CancellationToken cancellationToken) =>
        notifications.GetRecentAsync(User.GetUserId(), cancellationToken);

    [HttpPost("{id:guid}/read")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> MarkRead(Guid id, CancellationToken cancellationToken) =>
        await notifications.MarkReadAsync(User.GetUserId(), id, cancellationToken) ? NoContent() : NotFound();

    [HttpPost("read-all")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> MarkAllRead(CancellationToken cancellationToken)
    {
        await notifications.MarkAllReadAsync(User.GetUserId(), cancellationToken);
        return NoContent();
    }
}
