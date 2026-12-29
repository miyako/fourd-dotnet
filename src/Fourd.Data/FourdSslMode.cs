namespace Fourd.Data;

/// <summary>Whether and how a connection is encrypted.</summary>
public enum FourdSslMode
{
    /// <summary>No encryption. Password and data can be read on the way.</summary>
    Disabled,
    /// <summary>Encrypts if the server does, and falls back to plain text. Protects from nobody who can change the traffic.</summary>
    Preferred,
    /// <summary>Encrypts, but accepts any certificate.</summary>
    Required,
    /// <summary>Accepts certificates that a trusted authority issued, for whatever name.</summary>
    VerifyCA,
    /// <summary>Accepts only a trusted certificate for the name of the host. The only mode that proves who the server is.</summary>
    VerifyFull,
}
