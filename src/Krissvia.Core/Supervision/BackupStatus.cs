namespace Krissvia.Core.Supervision;

/// <summary>
/// Ce que le dossier des sauvegardes dit de la dernière sauvegarde et de la dernière copie hors de la machine. Le
/// script <c>sauvegarde-krissvia.sh</c> y dépose ses archives <c>krissvia-*.tar.gz</c> et, s'il envoie une copie
/// ailleurs, deux marqueurs : la date de la dernière copie réussie, le message du dernier échec.
/// </summary>
/// <remarks>
/// La sauvegarde prévient elle-même par ntfy quand elle échoue, mais pas quand elle ne tourne plus du tout (timer
/// désactivé, machine restée éteinte, script supprimé). C'est ce silence que la supervision regarde : l'âge de la
/// dernière archive.
/// </remarks>
/// <param name="LastLocal">La plus récente archive ; null : dossier vide.</param>
/// <param name="LastRemote">La dernière copie hors de la machine réussie ; null : jamais.</param>
/// <param name="RemoteError">Le message du dernier échec de copie, s'il est plus récent que la dernière réussite.</param>
/// <param name="RemoteErrorAt">L'instant de ce dernier échec.</param>
public sealed record BackupStatus(DateTimeOffset? LastLocal, DateTimeOffset? LastRemote, string? RemoteError = null, DateTimeOffset? RemoteErrorAt = null)
{
    public const string ArchivePattern = "krissvia-*.tar.gz";
    public const string RemoteOkMarker = ".copie-distante-ok";
    public const string RemoteErrorMarker = ".copie-distante-echec";

    /// <summary>Une copie distante a été tentée au moins une fois : sinon, rien à surveiller de ce côté.</summary>
    public bool RemoteConfigured => LastRemote is not null || RemoteError is not null;

    /// <summary>
    /// Lit le dossier. Null s'il n'existe pas (machine de développement, sauvegarde pas installée) : rien à surveiller,
    /// plutôt qu'une alerte « aucune sauvegarde » sur un PC qui n'en a jamais eu.
    /// </summary>
    public static BackupStatus? Read(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return null;

        var dossier = new DirectoryInfo(directory);
        var derniere = dossier.EnumerateFiles(ArchivePattern).Select(f => (DateTimeOffset?)Utc(f)).Max();
        var ok = new FileInfo(Path.Combine(directory, RemoteOkMarker));
        var echec = new FileInfo(Path.Combine(directory, RemoteErrorMarker));

        DateTimeOffset? reussite = ok.Exists ? Utc(ok) : null;
        // Un échec plus ancien que la dernière réussite est réglé : on ne le raconte plus.
        if (!echec.Exists || (reussite is { } r && Utc(echec) <= r)) return new BackupStatus(derniere, reussite);

        var message = File.ReadAllText(echec.FullName).Trim().ReplaceLineEndings(" ");
        if (message.Length == 0) message = "raison inconnue";
        if (message.Length > 300) message = message[..300] + "…";
        return new BackupStatus(derniere, reussite, message, Utc(echec));
    }

    private static DateTimeOffset Utc(FileInfo f) => new(f.LastWriteTimeUtc, TimeSpan.Zero);
}
