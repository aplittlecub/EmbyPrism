# EmbyPrism

EmbyPrism adds the **LGBT** tag and **LGBT** genre to movies and TV series in your Emby library when TMDB assigns them keyword **158718**. The source lists are [TMDB movies](https://www.themoviedb.org/keyword/158718-lgbt/movie) and [TMDB TV shows](https://www.themoviedb.org/keyword/158718-lgbt/tv).

## Install

Download the [EmbyPrism 1.1.1 plugin DLL](https://github.com/aplittlecub/EmbyPrism/raw/refs/heads/main/dist/EmbyPrism.dll).

1. Use Emby Server 4.9.1.90 or later. Locate the server data folder from the Emby Dashboard.
2. Copy `EmbyPrism.dll` directly into the `plugins` directory inside that folder. On a typical Windows installation this is `%APPDATA%\Emby-Server\programdata\plugins`.
3. Restart Emby Server, sign in as an administrator and open **Dashboard → Plugins → EmbyPrism → Settings**.

## Get your TMDB API Read Access Token

1. Sign in to TMDB and open [Settings → API](https://www.themoviedb.org/settings/api).
2. If you haven’t registered for API access, use the application link on that page. Review the terms, complete the requested details and submit the application.
3. Once approved, copy the full value labelled **API Read Access Token**. Paste it into EmbyPrism settings and select **Save token**.

The token is stored in Emby’s plugin configuration XML. Anyone with access to that file or a backup can read it. You can replace or remove the token in settings. [TMDB application authentication](https://developer.themoviedb.org/docs/authentication-application)

## Run

Open **Dashboard → Scheduled Tasks → EmbyPrism → Apply LGBT tag and genre** and press the play button. The default trigger runs daily at **03:00 server time**. Edit the trigger in Emby to choose a different schedule.

The task collects the TMDB IDs of movies and series that still need a label. It reads the keyword-filtered [movie](https://developer.themoviedb.org/reference/discover-movie) and [TV](https://developer.themoviedb.org/reference/discover-tv) lists in pages and compares the IDs locally. Multiple editions share one match. The scan stops reading a list when it has found every candidate of that type.

For a small library, checking the remaining IDs individually can take fewer requests than downloading the rest of the list. The task also checks outstanding IDs individually if TMDB’s page limit or an incomplete set of results prevents a full comparison. [TMDB pagination limits](https://developer.themoviedb.org/docs/errors)

For items without a usable TMDB ID, the task tries the IMDb ID, then the TVDB ID for series. It requires an unambiguous result of the correct media type. If an item cannot be identified, use Emby’s **Identify** action or enter its TMDB ID in **Edit metadata**, then run the task again.

Each run fills in missing labels, preserves existing metadata and respects item and field locks. TV labels apply to the series. Existing labels remain if TMDB later removes the keyword. The Emby server log records how many library items were examined, updated or unresolved. You can rerun a cancelled or interrupted task.

## Build from source

With the .NET 8 SDK or later, run these commands from the repository root.

```sh
dotnet build EmbyPrism/EmbyPrism.csproj -c Release
dotnet test tests/EmbyPrism.Tests/EmbyPrism.Tests.csproj -c Release
```

The installable file is `EmbyPrism/bin/Release/netstandard2.0/EmbyPrism.dll`. It includes the thumbnail for **My Plugins**, the settings page, the token guide and the TMDB logo. For a public Emby catalog listing, use [EmbyPrism-thumb.png](EmbyPrism/EmbyPrism-thumb.png) in the package’s **Thumb Image** field.

## TMDB attribution

This product uses the TMDB API but is not endorsed or certified by TMDB.

Commercial API use requires a separate licence from TMDB. The settings page includes TMDB’s approved **Alt short (blue)** logo. [TMDB API terms and attribution guidance](https://developer.themoviedb.org/docs/faq) · [Official TMDB logos](https://www.themoviedb.org/about/logos-attribution)
