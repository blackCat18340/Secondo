//! Reads a Spotify playlist over the client protocol, for the playlists the
//! Web API refuses to list.
//!
//! Since February 2026 the Web API returns a playlist's items only to its
//! owner or a collaborator. Everyone else gets 403, and the public embed page
//! that is left stops at 100 songs and carries no cover for any of them.
//!
//! Spotify's own clients do not use the Web API for this. They speak the
//! client protocol, where `/playlist/v2/playlist/{id}` returns the whole
//! playlist whoever owns it. That is what librespot implements and what every
//! open-source Spotify client -- ncspot, psst, spotify-player -- is built on,
//! so this is a few lines on top of librespot rather than a protocol of our
//! own.
//!
//! Authentication stays in ScreenBridge: it already stores Spotify tokens and
//! refreshes them, so this takes an access token on the command line and owns
//! no credentials of its own.
//!
//! ponytail: one binary, two subcommands, JSON on stdout. No daemon, no
//! socket, no config file -- the caller already has all three.

use std::{env, process::exit, sync::Arc};

use librespot_core::{
    authentication::Credentials, config::SessionConfig, session::Session, spotify_uri::SpotifyUri,
    Error,
};
use librespot_metadata::{image::ImageSize, Metadata, Playlist, Track};
use librespot_protocol::{
    extended_metadata::{BatchedEntityRequest, EntityRequest, ExtensionQuery},
    extension_kind::ExtensionKind,
    playlist4_external::SelectedListContent,
};
use protobuf::{EnumOrUnknown, Message};
use serde_json::json;
use tokio::sync::Semaphore;

/// Songs per batched request. Reading them one at a time -- which is what
/// librespot's own example does -- had Spotify refusing 187 of a 497-song
/// playlist with "rate limited"; the client's own batch endpoint asks for
/// a hundred at once and is refused none.
const SONGS_PER_REQUEST: usize = 100;

#[tokio::main(flavor = "multi_thread", worker_threads = 4)]
async fn main() {
    let args: Vec<String> = env::args().collect();
    let (command, token, uri) = match args.get(1).map(String::as_str) {
        Some("playlist") if args.len() == 4 => ("playlist", args[2].clone(), args[3].clone()),
        Some("library") if args.len() == 3 => ("library", args[2].clone(), String::new()),
        _ => {
            eprintln!(
                "usage: screenbridge-spotify playlist <access-token> <playlist-uri>
                        screenbridge-spotify library  <access-token>"
            );
            exit(2);
        }
    };

    if command == "library" {
        let session = connect(&token).await;
        library(&session).await;
        return;
    }

    let playlist_uri = match SpotifyUri::from_uri(&uri) {
        Ok(parsed) => parsed,
        Err(_) => {
            eprintln!("not a Spotify URI: {uri}");
            exit(2);
        }
    };

    let session = connect(&token).await;
    let playlist = match Playlist::get(&session, &playlist_uri).await {
        Ok(found) => found,
        Err(error) => {
            eprintln!("playlist read failed: {error}");
            exit(4);
        }
    };

    // The playlist answers with URIs; each song's name, artists and cover
    // are a second read. One request per song is what gets rate limited, so
    // they go a hundred at a time through the endpoint the Spotify client
    // itself uses for this.
    let ids: Vec<SpotifyUri> = playlist.tracks().cloned().collect();
    let expected = ids.len();
    let mut rows: Vec<(usize, Track)> = Vec::with_capacity(expected);
    for (batch, chunk) in ids.chunks(SONGS_PER_REQUEST).enumerate() {
        match batched_tracks(&session, chunk).await {
            Ok(found) => {
                for (offset, track) in found {
                    rows.push((batch * SONGS_PER_REQUEST + offset, track));
                }
            }
            Err(error) => {
                eprintln!("batch {batch} failed: {error}");
            }
        }
    }
    rows.sort_by_key(|(position, _)| *position);

    // A song that could not be read is left out rather than shown blank, and
    // the positions stay the playlist's own so a gap does not renumber what
    // comes after it.
    let items: Vec<_> = rows
        .into_iter()
        .map(|(position, track)| {
            json!({
                "position": position,
                "uri": track.id.to_uri().unwrap_or_default(),
                "title": track.name,
                "artist": track
                    .artists
                    .0
                    .iter()
                    .map(|artist| artist.name.clone())
                    .collect::<Vec<_>>()
                    .join(", "),
                "album": track.album.name,
                "albumUri": track.album.id.to_uri().unwrap_or_default(),
                // Largest first is what a deck key wants; the caller picks.
                "cover": cover_url(&track),
                "durationMs": track.duration,
            })
        })
        .collect();

    println!(
        "{}",
        json!({
            "name": playlist.name(),
            "length": playlist.length,
            "missing": expected.saturating_sub(items.len()),
            "items": items,
        })
    );
}

/// A session on Spotify's access point, with the token the caller supplies.
///
/// The token must carry the `streaming` scope: without it the access point
/// answers "Bad credentials", which looks nothing like a scope problem.
async fn connect(token: &str) -> Session {
    let session = Session::new(SessionConfig::default(), None);
    if let Err(error) = session.connect(Credentials::with_access_token(token), false).await {
        eprintln!("connect failed: {error}");
        exit(3);
    }
    session
}

/// The account's own playlists, in the order Spotify keeps them.
///
/// `/playlist/v2/user/{me}/rootlist` is where the Spotify client reads this,
/// so it needs no Web API call and spends no quota -- the account listing was
/// the last read the deck made on every start.
///
/// ponytail: each playlist's name and length is a read of its own, because
/// the batch endpoint's playlist extension has no public message definition
/// to parse. Four at a time is enough for a library of tens; if someone has
/// hundreds, batch PLAYLIST_ATTRIBUTES_V2 once its shape is known.
async fn library(session: &Session) {
    let listing = match session.spclient().get_rootlist(0, None).await {
        Ok(bytes) => bytes,
        Err(error) => {
            eprintln!("rootlist failed: {error}");
            exit(4);
        }
    };
    let rootlist = match SelectedListContent::parse_from_bytes(&listing) {
        Ok(parsed) => parsed,
        Err(error) => {
            eprintln!("rootlist unreadable: {error}");
            exit(4);
        }
    };

    // The rootlist carries folder markers as well as playlists.
    let uris: Vec<String> = rootlist
        .contents
        .items
        .iter()
        .map(|item| item.uri().to_string())
        .filter(|uri| uri.starts_with("spotify:playlist:"))
        .collect();

    let slots = Arc::new(Semaphore::new(4));
    let mut reads = Vec::with_capacity(uris.len());
    for (position, uri) in uris.into_iter().enumerate() {
        let slots = slots.clone();
        let session = session.clone();
        reads.push(tokio::spawn(async move {
            let _slot = slots.acquire().await.ok()?;
            let parsed = SpotifyUri::from_uri(&uri).ok()?;
            match Playlist::get(&session, &parsed).await {
                Ok(playlist) => Some(json!({
                    "position": position,
                    "uri": uri,
                    "name": playlist.name(),
                    "count": playlist.length,
                })),
                Err(error) => {
                    eprintln!("{uri} failed: {error}");
                    None
                }
            }
        }));
    }
    let mut items = Vec::with_capacity(reads.len());
    for read in reads {
        if let Ok(Some(found)) = read.await {
            items.push(found);
        }
    }
    items.sort_by_key(|item| item["position"].as_u64().unwrap_or_default());
    println!("{}", json!({ "items": items }));
}

/// The songs of one batch, by their offset within it.
///
/// `/extended-metadata/v0/extended-metadata` is how the Spotify client reads
/// a screen full of songs: one POST naming every entity it wants. The reply
/// carries each song's own protobuf, which is the same message a single-song
/// read returns, so librespot's own conversion applies unchanged.
async fn batched_tracks(session: &Session, ids: &[SpotifyUri]) -> Result<Vec<(usize, Track)>, Error> {
    let request = BatchedEntityRequest {
        entity_request: ids
            .iter()
            .map(|id| EntityRequest {
                entity_uri: id.to_uri().unwrap_or_default(),
                query: vec![ExtensionQuery {
                    extension_kind: EnumOrUnknown::new(ExtensionKind::TRACK_V4),
                    ..Default::default()
                }],
                ..Default::default()
            })
            .collect(),
        ..Default::default()
    };
    let reply = session.spclient().get_extended_metadata(request).await?;
    let mut found = Vec::with_capacity(ids.len());
    for array in reply.extended_metadata {
        for entity in array.extension_data {
            let Some(data) = entity.extension_data.as_ref() else { continue };
            let Ok(message) = <Track as Metadata>::Message::parse_from_bytes(&data.value) else {
                continue;
            };
            let Ok(track) = Track::try_from(&message) else { continue };
            // The reply is not promised in the order it was asked for, so
            // each song is placed by the URI it came back under.
            if let Some(at) = ids
                .iter()
                .position(|id| id.to_uri().map(|uri| uri == entity.entity_uri).unwrap_or(false))
            {
                found.push((at, track));
            }
        }
    }
    Ok(found)
}

/// Spotify serves a cover by its file id; the id is what the protocol carries.
fn cover_url(track: &Track) -> Option<String> {
    let covers = &track.album.covers.0;
    let pick = covers
        .iter()
        .find(|image| image.size == ImageSize::LARGE)
        .or_else(|| covers.iter().max_by_key(|image| image.width))
        .or_else(|| covers.first())?;
    Some(format!("https://i.scdn.co/image/{}", pick.id))
}
