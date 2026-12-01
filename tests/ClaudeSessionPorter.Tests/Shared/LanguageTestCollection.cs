using Xunit;

namespace ClaudeSessionPorter.Tests.Shared;

/// <summary>
/// AppLanguage is a process-wide static, so every test class that switches or depends on the
/// language runs in this collection (serially) to avoid races between parallel classes.
/// </summary>
[CollectionDefinition("Language", DisableParallelization = true)]
public sealed class LanguageTestCollection;
