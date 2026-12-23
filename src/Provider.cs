// The music service. Nothing else in C# knows about its page, only its bridge does.
//
// To add another one: write its bridge in src/providers and describe it here. A bridge is a script that runs in the
// service's page and leaves window.__ytm with the functions that youtube-music.js has: state, search, playlists, playSong...
// with the same arguments and results. A song or a playlist is { id, title, artist, dur, img }.
class Provider
{
    public string Name, HomeUrl;
    public string Bridge;        // file in src/providers, embedded in the program
    public string ReadyCheck;    // expression that is true once the page can be used
    public string LikedPlaylist; // id of the list of liked songs
    public string[] ImageHosts;  // album art is only downloaded from here

    public static readonly Provider Current = new Provider
    {
        Name = "YouTube Music",
        HomeUrl = "https://music.youtube.com/",
        Bridge = "youtube-music.js",
        ReadyCheck = "(()=>{const a=document.querySelector('ytmusic-app');return !!(a&&a.networkManager&&document.getElementById('movie_player')&&document.querySelector('ytmusic-player-queue'))})()",
        LikedPlaylist = "LM",
        ImageHosts = new[] { ".googleusercontent.com", ".ytimg.com", ".ggpht.com" }
    };
}
