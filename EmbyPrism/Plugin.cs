using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Serialization;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace EmbyPrism;

public sealed class PluginConfiguration : BasePluginConfiguration
{
    // Persisted by Emby's XML serializer. The dashboard only needs to know if it is set.
    [IgnoreDataMember]
    public string ApiReadAccessToken { get; set; }

    [XmlIgnore]
    public bool HasToken => !string.IsNullOrWhiteSpace(ApiReadAccessToken);

    [XmlIgnore]
    public string NewToken { get; set; }
}

public sealed class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages, IHasThumbImage
{
    internal static Plugin Instance { get; private set; }

    public Plugin(IApplicationPaths paths, IXmlSerializer serializer) : base(paths, serializer)
    {
        Instance = this;
    }

    public override string Name => "EmbyPrism";
    public override string Description => "Adds the LGBT tag and genre to movies and series with TMDB’s LGBT keyword.";
    public override Guid Id => new Guid("2b7b1dc2-17ad-4c00-9fd7-ce9b5b1c4628");

    public ImageFormat ThumbImageFormat => ImageFormat.Png;

    public Stream GetThumbImage() =>
        typeof(Plugin).Assembly.GetManifestResourceStream(typeof(Plugin), "EmbyPrism-thumb.png")
        ?? throw new InvalidOperationException("The embedded EmbyPrism thumbnail is missing.");

    public override void UpdateConfiguration(BasePluginConfiguration configuration)
    {
        var incoming = (PluginConfiguration)configuration;
        incoming.ApiReadAccessToken = incoming.NewToken?.Trim() ?? Configuration.ApiReadAccessToken;
        incoming.NewToken = null;
        base.UpdateConfiguration(incoming);
    }

    public IEnumerable<PluginPageInfo> GetPages()
    {
        yield return new PluginPageInfo
        {
            Name = "EmbyPrism",
            EmbeddedResourcePath = "EmbyPrism.Configuration.settings.html",
            IsMainConfigPage = true
        };
        yield return new PluginPageInfo
        {
            Name = "EmbyPrismSettingsJS",
            EmbeddedResourcePath = "EmbyPrism.Configuration.settings.js"
        };
    }
}
