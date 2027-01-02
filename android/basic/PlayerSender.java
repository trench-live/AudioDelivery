package local.audiodelivery;

/** The basic sender streams audio only. It never controls a local player. */
final class PlayerSender {
    PlayerSender(Stream service,String link){}
    void changed(){}
    void command(Stream.Transport from,PlayerChannel.Command cmd){}
    void close(){}
}
