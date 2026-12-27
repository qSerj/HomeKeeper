using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace HomeKeeper;

internal sealed record ObjectCard(string? Source, string Prefix, string Description)
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly Regex Opening = new(@"\A---(?:\r\n|\n|\r|\z)");
    private static readonly Regex Closing = new(@"(?:(?<=\n)|(?<=\r)(?!\n))---(?:\r\n|\n|\r|\z)");

    public static ObjectCard Read(string folder)
    {
        string path = Path.Combine(folder, "README.md");
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new InvalidDataException($"Ожидался обычный файл: {path}");
        }
        catch (FileNotFoundException)
        {
            return new ObjectCard(null, string.Empty, string.Empty);
        }

        try
        {
            return Parse(Utf8.GetString(File.ReadAllBytes(path)));
        }
        catch (Exception error) when (error is DecoderFallbackException or InvalidDataException or YamlException)
        {
            throw new InvalidDataException($"Повреждено описание «{path}». {error.Message}", error);
        }
    }

    public ObjectCard Save(string root, string folder, string description)
    {
        if (description == Description)
            return this;

        Warehouse.Open(root);
        Warehouse.CheckCatalogFolder(root, folder);
        string path = Path.Combine(folder, "README.md");
        string prefix = Prefix;
        if (prefix.EndsWith("---", StringComparison.Ordinal))
            prefix += Environment.NewLine;

        if (prefix.Length <= 1 && Opening.IsMatch(description))
            throw new InvalidDataException("Начальная строка из трёх дефисов зарезервирована для метаданных.");

        string content = prefix + description;
        var card = Parse(content);
        if (card.Prefix != prefix || card.Description != description)
            throw new InvalidDataException("Начальная строка из трёх дефисов зарезервирована для метаданных.");

        string temporary = Path.Combine(folder, ".homekeeper-" + Path.GetRandomFileName());
        bool created = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                created = true;
                stream.Write(Utf8.GetBytes(content));
                stream.Flush(flushToDisk: true);
            }

            if (Utf8.GetString(File.ReadAllBytes(temporary)) != content)
                throw new IOException($"Не удалось проверить подготовленное описание: {temporary}");

            if (Read(folder).Source != Source)
                throw new IOException($"Файл «{path}» изменился. Скопируйте свой текст и откройте склад заново.");

            if (Source is null)
                File.Move(temporary, path);
            else
                File.Replace(temporary, path, null);

            created = false;
            return card;
        }
        finally
        {
            if (created)
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (Exception error) when (Warehouse.IsStorageError(error))
                {
                    // При отказе файловой системы временная копия остаётся рядом с описанием.
                }
            }
        }
    }

    private static ObjectCard Parse(string source)
    {
        string bom = source.StartsWith('\uFEFF') ? "\uFEFF" : string.Empty;
        string text = source[bom.Length..];
        var start = Opening.Match(text);
        if (!start.Success)
            return new ObjectCard(source, bom, text);

        var end = Closing.Match(text, start.Length);
        if (!end.Success)
            throw new InvalidDataException("Отсутствует закрывающая строка блока YAML.");

        string metadata = text[start.Length..end.Index];
        try
        {
            var yaml = new YamlStream();
            yaml.Load(new StringReader(metadata));
        }
        catch (YamlException error)
        {
            throw new InvalidDataException("Некорректный блок YAML.", error);
        }

        int body = end.Index + end.Length;
        return new ObjectCard(source, bom + text[..body], text[body..]);
    }
}
