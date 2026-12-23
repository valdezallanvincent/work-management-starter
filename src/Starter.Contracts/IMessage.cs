namespace Starter.Contracts;

/// <summary>
/// Something one part of the system tells another. The name is versioned and separate from the class
/// name, so a class can be renamed without breaking messages that are already on their way.
/// </summary>
public interface IMessage
{
    static abstract string Name { get; }
}
