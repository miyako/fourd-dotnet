namespace Fourd.Data;

/// <summary>The data types of 4D, named as in its SQL.</summary>
public enum FourdDbType
{
    /// <summary>Not known, or for a parameter: decided by its value.</summary>
    Unknown,
    /// <summary>Boolean; <see cref="bool"/>.</summary>
    Boolean,
    /// <summary>Integer; <see cref="short"/>.</summary>
    SmallInt,
    /// <summary>Long Integer; <see cref="int"/>.</summary>
    Integer,
    /// <summary>Integer 64 bits; <see cref="long"/>.</summary>
    BigInt,
    /// <summary>Real; <see cref="double"/>.</summary>
    Real,
    /// <summary>4D's former extended real. Its values cannot be read; cast the column to REAL.</summary>
    Float,
    /// <summary>Date, without a time of day; as a parameter only.</summary>
    Date,
    /// <summary>Date, which in SQL can have a time of day; <see cref="DateTime"/>.</summary>
    Timestamp,
    /// <summary>Time; <see cref="TimeSpan"/>. Can be longer than a day.</summary>
    Interval,
    /// <summary>Alpha and UUID; <see cref="string"/>.</summary>
    VarChar,
    /// <summary>Text; <see cref="string"/>.</summary>
    Text,
    /// <summary>UUID; <see cref="Guid"/>. As a parameter only: a result does not tell it from <see cref="VarChar"/>.</summary>
    Uuid,
    /// <summary>BLOB; an array of <see cref="byte"/>.</summary>
    Blob,
    /// <summary>Picture; an array of <see cref="byte"/>. Not possible as a parameter.</summary>
    Picture,
    /// <summary>Object, in 4D's own binary format; an array of <see cref="byte"/>. Not possible as a parameter.</summary>
    Object,
}
