use std::{env, io, process::exit, sync::Arc};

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

const SONGS_PER_REQUEST: usize = 100;

#[tokio::main(flavor = "multi_thread", worker_threads = 4)]
async fn main() {
    let args: Vec<String> = env::args().collect();
    let (command, uri) = match args.get(1).map(String::as_str) {
        Some("playlist") if args.len() == 3 => ("playlist", args[2].clone()),
        Some("library") if args.len() == 2 => ("library", String::new()),
        _ => {
            eprintln!(
                "usage: secondo-spotify playlist <playlist-uri>
                        secondo-spotify library
       with the access token on the first line of stdin"
            );
            exit(2);
        }
    };
    let mut token = String::new();
    if io::stdin().read_line(&mut token).is_err() || token.trim().is_empty() {
        eprintln!("no access token on stdin");
        exit(2);
    }
    let token = token.trim().to_owned();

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

async fn connect(token: &str) -> Session {
    let session = Session::new(SessionConfig::default(), None);
    if let Err(error) = session.connect(Credentials::with_access_token(token), false).await {
        eprintln!("connect failed: {error}");
        exit(3);
    }
    session
}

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

fn cover_url(track: &Track) -> Option<String> {
    let covers = &track.album.covers.0;
    let pick = covers
        .iter()
        .find(|image| image.size == ImageSize::LARGE)
        .or_else(|| covers.iter().max_by_key(|image| image.width))
        .or_else(|| covers.first())?;
    Some(format!("https://i.scdn.co/image/{}", pick.id))
}
