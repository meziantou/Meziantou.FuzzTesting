//! What the threads use to send data to each other through the system: the sockets, the pipes and the files.
//!
//! Who receives data comes after who sent it. The two ends of a connection are different objects, so they are recognized
//! by their addresses, which both ends know.

use std::hash::{DefaultHasher, Hash, Hasher};

/// Different connections and files can get the same number, which can only hide a race. In return, the memory used doesn't
/// grow with each connection.
const CHANNEL_COUNT: u64 = 8192;

/// A direction of a connection, or a file.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) struct Channel(pub(crate) usize);

impl Channel {
    /// The one of everything that can't be told apart: the datagrams and the pipes.
    pub(crate) const SHARED: Self = Self(0);

    fn new(identity: impl Hash) -> Self {
        let mut hasher = DefaultHasher::new();
        identity.hash(&mut hasher);
        let number = hasher.finish().checked_rem(CHANNEL_COUNT).unwrap_or(0);
        Self(usize::try_from(number).unwrap_or(0).saturating_add(1))
    }

    /// The same file can be written with another case on some systems.
    pub(crate) fn of_file(path: &[u16]) -> Self {
        let lower =
            |unit: &u16| u8::try_from(*unit).map_or(*unit, |c| c.to_ascii_lowercase().into());
        Self::new(path.iter().map(lower).collect::<Vec<u16>>())
    }
}

/// What a socket uses in each direction.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) struct Channels {
    pub(crate) send: Channel,
    pub(crate) receive: Channel,
}

impl Channels {
    pub(crate) const SHARED: Self = Self {
        send: Channel::SHARED,
        receive: Channel::SHARED,
    };

    /// Asks the system for the channels of a socket. `None` when the socket is not connected, or not anymore.
    ///
    /// The calls don't wait for anything, and are safe with any number: another thread can close the socket at any time.
    pub(crate) fn of_socket(handle: usize) -> Option<Self> {
        if !system::is_stream(handle) {
            return Some(Self::SHARED);
        }

        system::ends(handle).map(|ends| Self {
            send: Channel::new((&ends.local, &ends.remote)),
            receive: Channel::new((&ends.remote, &ends.local)),
        })
    }
}

/// The addresses of a connection.
#[derive(Debug, PartialEq, Eq)]
struct Ends {
    local: String,
    remote: String,
}

/// An IPv4 address can also be written as an IPv6 one, and the two ends can use a different way.
fn describe(address: std::net::SocketAddr) -> String {
    format!("{} {}", address.ip().to_canonical(), address.port())
}

fn internet_ends(stream: &std::net::TcpStream) -> Option<Ends> {
    Some(Ends {
        local: describe(stream.local_addr().ok()?),
        remote: describe(stream.peer_addr().ok()?),
    })
}

/// A socket that only exists for the duration of a call: the standard library must not close it.
type Borrowed<T> = std::mem::ManuallyDrop<T>;

const STREAM: i32 = 1;

#[cfg(unix)]
mod system {
    use std::ffi::c_void;
    use std::net::TcpStream;
    use std::os::fd::{FromRawFd, RawFd};
    use std::os::unix::net::UnixStream;

    use super::{Borrowed, Ends, STREAM, internet_ends};

    #[cfg(target_os = "linux")]
    const SOCKET_LEVEL: i32 = 1;
    #[cfg(target_os = "linux")]
    const SOCKET_TYPE: i32 = 3;
    #[cfg(not(target_os = "linux"))]
    const SOCKET_LEVEL: i32 = 0xFFFF;
    #[cfg(not(target_os = "linux"))]
    const SOCKET_TYPE: i32 = 0x1008;

    unsafe extern "C" {
        fn getsockopt(
            socket: RawFd,
            level: i32,
            name: i32,
            value: *mut c_void,
            length: *mut u32,
        ) -> i32;
    }

    fn descriptor(handle: usize) -> Option<RawFd> {
        RawFd::try_from(handle).ok()
    }

    /// The pipes of .NET also use its sockets, but they are not sockets for the system.
    pub(super) fn is_stream(handle: usize) -> bool {
        let (mut value, mut length) = (0_i32, 4_u32);
        descriptor(handle).is_some_and(|socket| {
            // SAFETY: the buffer has the given length, and the system refuses what is not a socket.
            let result = unsafe {
                getsockopt(
                    socket,
                    SOCKET_LEVEL,
                    SOCKET_TYPE,
                    (&raw mut value).cast(),
                    &raw mut length,
                )
            };
            result == 0 && value == STREAM
        })
    }

    pub(super) fn ends(handle: usize) -> Option<Ends> {
        let socket = descriptor(handle)?;
        // SAFETY: the number is not negative, and the socket is not closed at the end.
        let stream = Borrowed::new(unsafe { TcpStream::from_raw_fd(socket) });
        internet_ends(&stream).or_else(|| {
            // SAFETY: same as above.
            let stream = Borrowed::new(unsafe { UnixStream::from_raw_fd(socket) });
            // The client often has no address: all the connections to the same address are not distinguished
            Some(Ends {
                local: format!("{:?}", stream.local_addr().ok()?),
                remote: format!("{:?}", stream.peer_addr().ok()?),
            })
        })
    }
}

#[cfg(windows)]
mod system {
    use std::ffi::c_void;
    use std::net::TcpStream;
    use std::os::windows::io::{FromRawSocket, RawSocket};

    use super::{Borrowed, Ends, STREAM, internet_ends};

    const SOCKET_LEVEL: i32 = 0xFFFF;
    const SOCKET_TYPE: i32 = 0x1008;

    #[link(name = "ws2_32")]
    unsafe extern "system" {
        fn getsockopt(
            socket: RawSocket,
            level: i32,
            name: i32,
            value: *mut c_void,
            length: *mut i32,
        ) -> i32;
    }

    /// `INVALID_SOCKET` is the highest number.
    fn socket(handle: usize) -> Option<RawSocket> {
        (handle != usize::MAX)
            .then(|| RawSocket::try_from(handle).ok())
            .flatten()
    }

    pub(super) fn is_stream(handle: usize) -> bool {
        let (mut value, mut length) = (0_i32, 4_i32);
        socket(handle).is_some_and(|socket| {
            // SAFETY: the buffer has the given length, and the system refuses what is not a socket.
            let result = unsafe {
                getsockopt(
                    socket,
                    SOCKET_LEVEL,
                    SOCKET_TYPE,
                    (&raw mut value).cast(),
                    &raw mut length,
                )
            };
            result == 0 && value == STREAM
        })
    }

    pub(super) fn ends(handle: usize) -> Option<Ends> {
        // SAFETY: the number is valid, and the socket is not closed at the end.
        let stream = Borrowed::new(unsafe { TcpStream::from_raw_socket(socket(handle)?) });
        internet_ends(&stream)
    }
}

#[cfg(test)]
mod tests {
    use std::net::{TcpListener, TcpStream, UdpSocket};

    use super::*;

    #[cfg(unix)]
    fn handle(socket: &impl std::os::fd::AsRawFd) -> usize {
        usize::try_from(socket.as_raw_fd()).unwrap()
    }

    #[cfg(windows)]
    fn handle(socket: &impl std::os::windows::io::AsRawSocket) -> usize {
        usize::try_from(socket.as_raw_socket()).unwrap()
    }

    fn reversed(ends: Ends) -> Ends {
        Ends {
            local: ends.remote,
            remote: ends.local,
        }
    }

    #[test]
    fn both_ends_of_a_connection_agree() {
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let client = TcpStream::connect(listener.local_addr().unwrap()).unwrap();
        let (server, _) = listener.accept().unwrap();
        let ends = system::ends(handle(&client)).unwrap();
        assert_ne!(ends.local, ends.remote);
        assert_eq!(ends, reversed(system::ends(handle(&server)).unwrap()));
        let client_channels = Channels::of_socket(handle(&client)).unwrap();
        let server_channels = Channels::of_socket(handle(&server)).unwrap();
        assert_eq!(client_channels.send, server_channels.receive);
        assert_eq!(client_channels.receive, server_channels.send);
        assert_ne!(client_channels.send, Channel::SHARED);
        // The sockets are still open
        assert!(client.peer_addr().is_ok());
        assert_eq!(Channels::of_socket(handle(&listener)), None);
    }

    #[test]
    fn what_has_no_connection_is_shared() {
        let socket = UdpSocket::bind("127.0.0.1:0").unwrap();
        assert_eq!(Channels::of_socket(handle(&socket)), Some(Channels::SHARED));
        assert_eq!(Channels::of_socket(usize::MAX), Some(Channels::SHARED));
    }

    #[test]
    fn an_address_has_one_description() {
        let v4 = "127.0.0.1:80".parse().unwrap();
        let v6 = "[::ffff:127.0.0.1]:80".parse().unwrap();
        assert_eq!(describe(v4), describe(v6));
    }

    #[test]
    fn a_file_is_identified_by_its_path() {
        let file = |path: &str| Channel::of_file(&path.encode_utf16().collect::<Vec<u16>>());
        assert_eq!(file("/tmp/A"), file("/tmp/a"));
        assert_ne!(file("/tmp/a"), file("/tmp/b"));
        assert_ne!(file(""), Channel::SHARED);
    }
}
