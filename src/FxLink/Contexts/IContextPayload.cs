namespace FxLink.Contexts;

public interface IContextPayload
{
    T GetPayload<T>();
    bool TryGetPayload<T>(out T payload);
    void SetPayload<T>(T payload);
}