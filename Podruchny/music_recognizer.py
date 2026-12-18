import asyncio
import json
import os
import sys
import tempfile
import wave
import urllib.parse
import urllib.request

import numpy as np
import soundcard as sc
from shazamio import Shazam


def capture_system_audio(seconds=12):
    speaker = sc.default_speaker()
    if speaker is None:
        raise RuntimeError('Не найдено устройство вывода звука Windows.')
    loopback = sc.get_microphone(id=str(speaker.name), include_loopback=True)
    sample_rate = 44100
    audio = loopback.record(samplerate=sample_rate, numframes=int(seconds * sample_rate), channels=1)
    if audio is None or len(audio) == 0:
        raise RuntimeError('Не удалось записать системный звук.')
    audio = np.asarray(audio).reshape(-1)
    audio = np.clip(audio, -1.0, 1.0)
    pcm = (audio * 32767).astype('<i2')
    fd, path = tempfile.mkstemp(suffix='.wav', prefix='pchelper_shazam_')
    os.close(fd)
    with wave.open(path, 'wb') as wav:
        wav.setnchannels(1)
        wav.setsampwidth(2)
        wav.setframerate(sample_rate)
        wav.writeframes(pcm.tobytes())
    return path



def find_cover_from_itunes(title, artist):
    """Fallback artwork lookup when Shazam omits its image field."""
    try:
        term = (artist + " " + title).strip()
        url = "https://itunes.apple.com/search?" + urllib.parse.urlencode({
            "term": term, "entity": "song", "limit": 5
        })
        request = urllib.request.Request(url, headers={"User-Agent": "Podruchny/1.0"})
        with urllib.request.urlopen(request, timeout=8) as response:
            data = json.loads(response.read().decode("utf-8"))
        results = data.get("results") or []
        # Prefer an exact/close title match; otherwise use the first result.
        wanted = title.casefold().strip()
        results.sort(key=lambda item: 0 if str(item.get("trackName", "")).casefold().strip() == wanted else 1)
        for item in results:
            artwork = item.get("artworkUrl512") or item.get("artworkUrl100") or ""
            if artwork:
                return artwork.replace("100x100bb", "600x600bb")
    except Exception:
        pass
    return ""


async def main():
    wav_path = None
    try:
        print(json.dumps({'status': 'recording', 'message': 'Записываю системный звук 12 секунд…'}, ensure_ascii=True), flush=True)
        wav_path = capture_system_audio(12)
        print(json.dumps({'status': 'recognizing', 'message': 'Ищу совпадение в каталоге Shazam…'}, ensure_ascii=True), flush=True)
        async with Shazam() as shazam:
            result = await shazam.recognize(wav_path)
        track = getattr(result, 'track', None) if result is not None else None
        if track is None and isinstance(result, dict):
            track = result.get('track') or {}
        title = track.get('title') if isinstance(track, dict) else getattr(track, 'title', None)
        artist = track.get('subtitle') if isinstance(track, dict) else getattr(track, 'subtitle', '')
        shazam_url = (track.get('shazam_url') or track.get('url') or '') if isinstance(track, dict) else (getattr(track, 'shazam_url', '') or '')
        images = track.get('images') or {} if isinstance(track, dict) else {}
        image = (images.get('coverarthq') or images.get('coverart') or images.get('background') or '') if isinstance(images, dict) else ''
        if isinstance(image, dict):
            image = image.get('url') or image.get('href') or ''
        if not image and isinstance(track, dict):
            # Some Shazam responses place artwork in album metadata.
            album = track.get('album') or {}
            if isinstance(album, dict):
                album_images = album.get('images') or {}
                if isinstance(album_images, dict):
                    image = album_images.get('coverarthq') or album_images.get('coverart') or ''
        if not image and title:
            image = find_cover_from_itunes(title, artist or '')
        if not title:
            print(json.dumps({'status': 'not_found', 'message': 'Shazam не смог определить песню. Попробуйте ещё раз, когда музыка будет звучать громче.'}, ensure_ascii=True))
        else:
            print(json.dumps({'status': 'success', 'title': title, 'artist': artist or '', 'url': shazam_url, 'image': image}, ensure_ascii=True))
    except Exception as exc:
        print(json.dumps({'status': 'error', 'message': str(exc)}, ensure_ascii=True))
    finally:
        if wav_path and os.path.exists(wav_path):
            try:
                os.remove(wav_path)
            except Exception:
                pass


if __name__ == '__main__':
    asyncio.run(main())
