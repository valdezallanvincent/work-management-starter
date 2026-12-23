using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Starter.Infrastructure.Persistence;

internal static class RowVersions
{
    public const string Property = "RowVersion";

    /// <summary>
    /// A row version that only tells the order of changes, for messages about this record. Unlike the one
    /// on work items it is not compared when saving, so two sign-ins at the same moment do not conflict.
    /// </summary>
    public static void HasUncheckedRowVersion<T>(this EntityTypeBuilder<T> builder)
        where T : class =>
        builder.Property<byte[]>(Property).HasColumnType("rowversion").ValueGeneratedOnAddOrUpdate().IsRequired();
}
