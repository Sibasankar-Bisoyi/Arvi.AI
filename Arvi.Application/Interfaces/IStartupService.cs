namespace Arvi.Application.Interfaces;

public interface IStartupService
{
    string Status { get; }
    Action Apply(bool enabled);
}
