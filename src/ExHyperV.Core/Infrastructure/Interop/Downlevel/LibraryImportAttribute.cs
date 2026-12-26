using System;

namespace System.Runtime.InteropServices;

// The guest CLR and .NET Standard predate this attribute. The SDK generator
// reads this contract at build time and emits exact entry points for both.
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
internal sealed class LibraryImportAttribute(string libraryName) : Attribute
{
    public string LibraryName { get; } = libraryName;
    public bool SetLastError { get; set; }
}
