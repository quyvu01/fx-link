namespace JobConsumer.Contracts;

// A job is described by a contract like any message: whoever submits it needs the contract, not the consumer.
public interface IConvertVideo
{
    string VideoPath { get; }
    int Seconds { get; }
}
