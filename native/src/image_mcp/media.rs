// SPDX-License-Identifier: AGPL-3.0-only
//! Check the container before touching a codec. Decode exactly one frame and
//! keep the original bytes untouched. A thumbnail is optional and never saved.
use std::ptr::{null, null_mut};
use windows::{
    Win32::{
        Foundation::{HGLOBAL, RPC_E_CHANGED_MODE},
        Graphics::Imaging::*,
        System::Com::{StructuredStorage::CreateStreamOnHGlobal, *},
    },
    core::GUID,
};

const MAX_BYTES: usize = 12 * 1024 * 1024;
const MAX_PREVIEW: usize = 36 * 1024;

pub struct Media {
    pub mime: &'static str,
    pub extension: &'static str,
    pub preview: Option<Vec<u8>>,
}

type Size = (u32, u32);

fn bounded((w, h): Size) -> bool {
    (1..=8192).contains(&w) && (1..=8192).contains(&h) && w * h <= 16 * 1024 * 1024
}

fn be32(b: &[u8]) -> Option<u32> {
    Some(u32::from_be_bytes(b.get(..4)?.try_into().ok()?))
}

fn le32(b: &[u8]) -> Option<u32> {
    Some(u32::from_le_bytes(b.get(..4)?.try_into().ok()?))
}

fn png_crc(data: &[u8]) -> u32 {
    let mut crc = !0u32;
    for &byte in data {
        crc ^= byte as u32;
        for _ in 0..8 {
            crc = (crc >> 1) ^ (0xedb8_8320 & 0u32.wrapping_sub(crc & 1));
        }
    }
    !crc
}

fn png(data: &[u8]) -> Option<Size> {
    let mut rest = data.strip_prefix(b"\x89PNG\r\n\x1a\n")?;
    let mut size = None;
    // WIC may tolerate an invalid zlib stream and return a blank frame.
    // Check the zlib header across chunk boundaries independently.
    let mut prefix = [0u8; 3];
    let mut compressed = 0usize;
    let mut closed = false;
    loop {
        let len = be32(rest)? as usize;
        let chunk = rest.get(4..8 + len)?;
        if png_crc(chunk) != be32(rest.get(8 + len..)?)? {
            return None;
        }
        rest = rest.get(12 + len..)?;
        match &chunk[..4] {
            b"IHDR" if len == 13 && size.is_none() => {
                if chunk[14..16] != [0, 0] || chunk[16] > 1 {
                    return None;
                }
                size = Some((be32(&chunk[4..])?, be32(&chunk[8..])?));
            }
            _ if size.is_none() => return None,
            b"IHDR" | b"acTL" | b"fcTL" | b"fdAT" => return None,
            b"IDAT" => {
                if closed {
                    return None;
                }
                if compressed < prefix.len() {
                    let take = (prefix.len() - compressed).min(len);
                    prefix[compressed..compressed + take].copy_from_slice(&chunk[4..4 + take]);
                }
                compressed += len;
            }
            b"IEND" => {
                let [cmf, flags, deflate] = prefix;
                let zlib = cmf & 15 == 8 && cmf >> 4 <= 7 && flags & 32 == 0
                    && u16::from_be_bytes([cmf, flags]) % 31 == 0 && deflate & 6 != 6;
                return size.filter(|_| zlib && compressed >= 8 && rest.is_empty() && len == 0);
            }
            _ => closed |= compressed > 0,
        }
    }
}

// Walk length-prefixed markers, ignoring stuffed bytes and restart markers
// inside entropy data. Progressive JPEG may have more than one scan.
fn jpeg(data: &[u8]) -> Option<Size> {
    let mut rest = data.strip_prefix(b"\xff\xd8")?;
    let mut size = None;
    let mut scanning = false;
    let mut has_scan = false;
    loop {
        if scanning {
            rest = rest.get(rest.iter().position(|&b| b == 0xff)?..)?;
        }
        rest = rest.strip_prefix(&[0xff])?;
        while let Some(next) = rest.strip_prefix(&[0xff]) {
            rest = next;
        }
        let (&tag, after) = rest.split_first()?;
        rest = after;
        match tag {
            0xd9 => return size.filter(|_| has_scan && rest.is_empty()),
            0x00 | 0xd0..=0xd7 if scanning => continue,
            0x00 | 0xd0..=0xd8 => return None,
            _ => {}
        }
        let length = u16::from_be_bytes(rest.get(..2)?.try_into().ok()?) as usize;
        let body = rest.get(2..length)?;
        rest = rest.get(length..)?;
        scanning = tag == 0xda;
        if scanning {
            size?;
            has_scan = true;
        }
        match tag {
            0xc0..=0xc2 if size.is_none() && body.len() >= 6 => {
                let h = u16::from_be_bytes([body[1], body[2]]);
                let w = u16::from_be_bytes([body[3], body[4]]);
                size = Some((w.into(), h.into()));
            }
            0xc0..=0xc3 | 0xc5..=0xc7 | 0xc9..=0xcb | 0xcd..=0xcf | 0xdc => return None,
            0xe2 if body.starts_with(b"MPF\0") => return None,
            _ => {}
        }
    }
}

fn webp(data: &[u8]) -> Option<Size> {
    let riff = data.strip_prefix(b"RIFF")?;
    if le32(riff)? as usize != data.len() - 8 {
        return None;
    }
    let mut rest = riff.get(4..)?.strip_prefix(b"WEBP")?;
    let mut canvas = None;
    let mut size = None;
    while !rest.is_empty() {
        let tag = rest.get(..4)?;
        let len = le32(rest.get(4..)?)? as usize;
        let body = rest.get(8..8 + len)?;
        rest = rest.get(8 + len + (len & 1)..)?;
        match tag {
            b"VP8X" if len == 10 && canvas.is_none() && size.is_none() => {
                if body[0] & 0x02 != 0 {
                    return None;
                }
                let w = le32(&body[4..])? & 0xff_ffff;
                let h = le32(&body[6..])? >> 8;
                canvas = Some((w + 1, h + 1));
            }
            b"VP8 " if size.is_none() && body.get(3..6)? == b"\x9d\x01\x2a" => {
                let bits = le32(&body[6..])?;
                size = Some((bits & 0x3fff, (bits >> 16) & 0x3fff));
            }
            b"VP8L" if size.is_none() => {
                let bits = le32(body.strip_prefix(b"\x2f")?)?;
                size = Some(((bits & 0x3fff) + 1, ((bits >> 14) & 0x3fff) + 1));
            }
            b"VP8 " | b"VP8L" | b"VP8X" | b"ANIM" | b"ANMF" => return None,
            _ => {}
        }
    }
    size.filter(|s| canvas.is_none_or(|c| c == *s))
}

struct Apartment;

impl Drop for Apartment {
    fn drop(&mut self) {
        // Only constructed for a successful CoInitializeEx on this thread.
        unsafe { CoUninitialize() };
    }
}

fn thumbnail(factory: &IWICImagingFactory, source: &IWICBitmapSource, (w, h): Size, edge: u32) -> Option<Vec<u8>> {
    let longest = w.max(h);
    let scaled = |n: u32| (n * longest.min(edge) / longest).max(1);
    let (width, height) = (scaled(w), scaled(h));
    // All objects stay on the COM thread. Encode pixels only, so the preview
    // cannot leak embedded file comments, EXIF data or another thumbnail.
    unsafe {
        let scaler = factory.CreateBitmapScaler().ok()?;
        scaler.Initialize(source, width, height, WICBitmapInterpolationModeFant).ok()?;
        let mut pixels = vec![0; (width * height * 4) as usize];
        scaler.CopyPixels(null(), width * 4, &mut pixels).ok()?;
        let stream = CreateStreamOnHGlobal(HGLOBAL::default(), true).ok()?;
        let encoder = factory.CreateEncoder(&GUID_ContainerFormatPng, null()).ok()?;
        encoder.Initialize(&stream, WICBitmapEncoderNoCache).ok()?;
        let mut frame = None;
        encoder.CreateNewFrame(&mut frame, null_mut()).ok()?;
        let frame = frame?;
        frame.Initialize(None).ok()?;
        frame.SetSize(width, height).ok()?;
        let mut format = GUID_WICPixelFormat32bppBGRA;
        frame.SetPixelFormat(&mut format).ok()?;
        if format != GUID_WICPixelFormat32bppBGRA {
            return None;
        }
        frame.WritePixels(height, width * 4, &pixels).ok()?;
        frame.Commit().ok()?;
        encoder.Commit().ok()?;
        let mut len = 0;
        stream.Seek(0, STREAM_SEEK_END, Some(&mut len)).ok()?;
        if len == 0 || len > MAX_PREVIEW as u64 {
            return None;
        }
        let mut png = vec![0u8; len as usize];
        let mut read = 0;
        stream.Seek(0, STREAM_SEEK_SET, None).ok()?;
        stream.Read(png.as_mut_ptr().cast(), len as u32, Some(&mut read)).ok().ok()?;
        (read as u64 == len).then_some(png)
    }
}

pub fn validate(bytes: &[u8], declared: Option<&str>) -> Option<Media> {
    if bytes.len() > MAX_BYTES {
        return None;
    }
    let (mime, extension, container, size): (_, _, GUID, Size) = if bytes.starts_with(b"\x89PNG") {
        ("image/png", "png", GUID_ContainerFormatPng, png(bytes)?)
    } else if bytes.starts_with(b"\xff\xd8") {
        ("image/jpeg", "jpg", GUID_ContainerFormatJpeg, jpeg(bytes)?)
    } else {
        ("image/webp", "webp", GUID_ContainerFormatWebp, webp(bytes)?)
    };
    if !bounded(size) || declared.is_some_and(|s| !s.split(';').next().unwrap_or("").trim().eq_ignore_ascii_case(mime)) {
        return None;
    }
    // The input slice stays alive until all decoders and the stream drop.
    // The full decode is required even when no preview can be encoded.
    unsafe {
        let init = CoInitializeEx(None, COINIT_MULTITHREADED);
        let _apartment = if init == RPC_E_CHANGED_MODE {
            None // The host already initialized a different apartment.
        } else {
            init.ok().ok()?;
            Some(Apartment)
        };
        let factory: IWICImagingFactory =
            CoCreateInstance(&CLSID_WICImagingFactory, None, CLSCTX_INPROC_SERVER).ok()?;
        let stream = factory.CreateStream().ok()?;
        stream.InitializeFromMemory(bytes).ok()?;
        let decoder = factory.CreateDecoder(&container, null()).ok()?;
        decoder.Initialize(&stream, WICDecodeMetadataCacheOnDemand).ok()?;
        if decoder.GetFrameCount().ok()? != 1 || decoder.GetContainerFormat().ok()? != container {
            return None;
        }
        let frame = decoder.GetFrame(0).ok()?;
        let (mut w, mut h) = (0, 0);
        frame.GetSize(&mut w, &mut h).ok()?;
        if (w, h) != size {
            return None;
        }
        let source = WICConvertBitmapSource(&GUID_WICPixelFormat32bppBGRA, &frame).ok()?;
        let mut pixels = vec![0u8; (w * h * 4) as usize];
        source.CopyPixels(null(), w * 4, &mut pixels).ok()?;
        drop(pixels);
        let preview = [144, 88].into_iter().find_map(|edge| thumbnail(&factory, &source, size, edge));
        Some(Media { mime, extension, preview })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const PNG: &[u8] = include_bytes!("../../../docs/M7.0/sun.png");
    const JPEG: &[u8] = include_bytes!("../../../resources/whale.jpg");
    const WEBP: &[u8] = b"RIFF\x1a\0\0\0WEBPVP8L\r\0\0\0\x2f\0\0\0\x10\x07\x10\x11\x11\x88\x88\xfe\x07\0";

    #[test]
    fn decode_static_images_and_bound_reencoded_previews() {
        for (data, mime, ext) in [(PNG, "image/png", "png"), (JPEG, "image/jpeg", "jpg")] {
            let media = validate(data, Some(mime)).expect("Windows PNG and JPEG codecs");
            assert_eq!((media.mime, media.extension), (mime, ext));
            let preview = media.preview.expect("PNG thumbnail");
            assert!(preview.len() <= MAX_PREVIEW);
            let (w, h) = png(&preview).expect("complete PNG");
            assert!(w.max(h) <= 144);
            assert!(validate(&preview, Some("Image/PNG; charset=binary")).is_some());
        }
    }

    #[test]
    fn reject_wrong_mime_appended_bytes_invalid_crc_and_truncation() {
        for data in [PNG, JPEG, WEBP] {
            for mime in ["", "text/html", "application/octet-stream", "image/gif"] {
                assert!(validate(data, Some(mime)).is_none());
            }
            for i in 0..32 {
                assert!(validate(&data[..i], None).is_none());
            }
            assert!(validate(&data[..data.len() - 1], None).is_none());
            assert!(validate(&[data, data].concat(), None).is_none());
        }
        let mut broken = PNG.to_vec();
        broken[80] ^= 1;
        assert!(validate(&broken, None).is_none());
        assert!(validate(&vec![0; MAX_BYTES + 1], None).is_none());
    }

    #[test]
    fn refuse_animations_decoding_bombs_and_invalid_pixels() {
        fn chunk(kind: &[u8], payload: &[u8]) -> Vec<u8> {
            let body = [kind, payload].concat();
            [&(payload.len() as u32).to_be_bytes()[..], &body, &png_crc(&body).to_be_bytes()].concat()
        }
        let animation = chunk(b"acTL", &[0, 0, 0, 2, 0, 0, 0, 0]);
        assert!(png(&[&PNG[..33], &animation, &PNG[33..]].concat()).is_none());
        for (w, h) in [(0u32, 15u32), (1, 8193), (8193, 2), (4096, 4097), (u32::MAX, 3)] {
            let header = chunk(b"IHDR", &[&w.to_be_bytes()[..], &h.to_be_bytes(), &PNG[24..29]].concat());
            let bytes = [&PNG[..8], &header, &PNG[33..]].concat();
            assert_eq!(png(&bytes), Some((w, h)));
            assert!(validate(&bytes, None).is_none());
        }
        let junk = chunk(b"IDAT", b"no pixel stream");
        let bytes = [&PNG[..33], &junk, &PNG[PNG.len()-12..]].concat();
        assert!(png(&bytes).is_none());
        assert!(validate(&bytes, None).is_none());
    }

    #[test]
    fn webp_still_requires_windows_codec_and_a_single_frame() {
        assert_eq!(webp(WEBP), Some((1, 1)));
        let decoded = validate(WEBP, Some("image/webp"));
        let available = unsafe {
            CoInitializeEx(None, COINIT_MULTITHREADED).ok().unwrap();
            let _apartment = Apartment;
            let factory: IWICImagingFactory =
                CoCreateInstance(&CLSID_WICImagingFactory, None, CLSCTX_INPROC_SERVER).unwrap();
            factory.CreateDecoder(&GUID_ContainerFormatWebp, null()).is_ok()
        };
        assert_eq!(decoded.is_some(), available);
        let mut animated = WEBP.to_vec();
        animated.extend_from_slice(b"ANMF\0\0\0\0");
        animated[4] += 8;
        assert!(webp(&animated).is_none());
    }
}
