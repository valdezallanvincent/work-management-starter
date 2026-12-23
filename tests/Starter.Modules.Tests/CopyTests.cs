using Starter.Assistant.Content;

namespace Starter.Modules.Tests;

/// <summary>The rules that keep a copy right when messages arrive late, twice or in the wrong order.</summary>
public sealed class CopyTests
{
    private readonly WorkItemCopy _item = new() { Id = Guid.NewGuid() };
    private readonly Document _comment = new() { Id = Guid.NewGuid(), WorkItemId = Guid.NewGuid(), IsComment = true };

    [Fact]
    public void An_older_version_is_refused_but_still_proves_that_the_original_exists()
    {
        Assert.True(_item.TryAdvance(version: 10, syncNumber: 1));

        Assert.False(_item.TryAdvance(version: 9, syncNumber: 2));

        Assert.Equal((10, 2), (_item.Version, _item.SyncNumber));
    }

    [Fact]
    public void A_repeated_version_changes_nothing()
    {
        _item.TryAdvance(10, 3);
        _item.SetTitle("Pilot scanners");

        Assert.True(_item.TryAdvance(10, 2));
        _item.SetTitle("Pilot scanners");

        Assert.Equal((10, 3, 10), (_item.Version, _item.SyncNumber, _item.TitleVersion));
    }

    [Fact]
    public void Only_a_different_title_or_text_makes_a_vector_out_of_date()
    {
        _item.TryAdvance(10, 1);
        _item.SetTitle("Pilot scanners");
        _item.TryAdvance(11, 1);
        _item.SetTitle("Pilot scanners");
        Assert.Equal(10, _item.TitleVersion);

        _comment.TryAdvance(20, 1);
        _comment.SetText("Agreed");
        _comment.TryAdvance(21, 1);
        _comment.SetText("Agreed");
        Assert.Equal(20, _comment.TextVersion);

        _comment.TryAdvance(22, 1);
        _comment.SetText("Not agreed");
        Assert.Equal(22, _comment.TextVersion);
    }

    [Fact]
    public void A_deleted_comment_does_not_come_back()
    {
        _comment.TryAdvance(20, 1);
        _comment.SetText("Secret");
        _comment.Delete();

        _comment.TryAdvance(21, 1);
        _comment.SetText("Secret");

        Assert.True(_comment.IsDeleted);
        Assert.Null(_comment.Text);
    }
}
