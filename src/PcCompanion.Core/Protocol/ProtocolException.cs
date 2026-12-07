namespace PcCompanion.Core.Protocol;

public sealed class ProtocolException : Exception
{
    public ProtocolException(string code, string message, bool fatal = true)
        : base(message)
    {
        Code = code;
        Fatal = fatal;
    }

    public string Code { get; }
    public bool Fatal { get; }
}
