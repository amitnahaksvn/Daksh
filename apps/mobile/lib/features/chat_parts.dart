import 'dart:math' as math;
import 'dart:typed_data';

import 'package:flutter/material.dart';

import '../core/api_client.dart';

/// Delivery ticks, as on the web: clock while sending, one tick sent, two delivered, blue when read.
class MessageTicks extends StatelessWidget {
  const MessageTicks(this.status, {super.key});
  final int? status;

  @override
  Widget build(BuildContext context) {
    final s = status;
    if (s == null) return const SizedBox.shrink();
    final (icon, label) = s >= 4
        ? (Icons.done_all, 'Read')
        : switch (s) {
            3 => (Icons.done_all, 'Delivered'),
            2 => (Icons.done, 'Sent'),
            1 => (Icons.schedule, 'Sending'),
            _ => (Icons.close, 'Failed'),
          };
    return Icon(icon, size: 14, semanticLabel: label, color: s >= 4 ? const Color(0xFF38BDF8) : Theme.of(context).colorScheme.onSurfaceVariant);
  }
}

/// A photo full screen over the chat: pinch to zoom, close to return.
class PhotoViewer extends StatelessWidget {
  const PhotoViewer({super.key, required this.bytes, required this.onOpenElsewhere});
  final Uint8List bytes;
  final VoidCallback onOpenElsewhere;

  @override
  Widget build(BuildContext context) => Scaffold(
        backgroundColor: Colors.black,
        appBar: AppBar(
          backgroundColor: Colors.black,
          foregroundColor: Colors.white,
          leading: IconButton(tooltip: 'Close photo', icon: const Icon(Icons.close), onPressed: () => Navigator.pop(context)),
          actions: [IconButton(tooltip: 'Open in another app', icon: const Icon(Icons.open_in_new), onPressed: onOpenElsewhere)],
        ),
        body: SizedBox.expand(child: InteractiveViewer(maxScale: 5, child: Image.memory(bytes, fit: BoxFit.contain))),
      );
}

/// The Google Maps address of a point.
String mapsUrl(ChatLocation l) => 'https://www.google.com/maps/search/?api=1&query=${l.latitude.toStringAsFixed(6)},${l.longitude.toStringAsFixed(6)}';

/// A shared place: a small OpenStreetMap picture centred on the point, which opens in Maps when tapped.
class LocationCard extends StatelessWidget {
  const LocationCard({super.key, required this.location, required this.onTap});
  final ChatLocation location;
  final VoidCallback onTap;

  static const _width = 240.0, _height = 140.0, _zoom = 15, _tile = 256.0;

  @override
  Widget build(BuildContext context) {
    // Where the point falls on the world map at this zoom, in pixels (Web Mercator).
    const tiles = 1 << _zoom;
    final x = (location.longitude + 180) / 360 * tiles * _tile;
    final lat = location.latitude.clamp(-85.0, 85.0) * math.pi / 180;
    final y = (1 - math.log(math.tan(lat) + 1 / math.cos(lat)) / math.pi) / 2 * tiles * _tile;
    final left = x - _width / 2, top = y - _height / 2;
    return InkWell(
      onTap: onTap,
      child: Semantics(
        label: 'Open ${location.name ?? 'location'} in Maps',
        button: true,
        child: SizedBox(
          width: _width,
          child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            ClipRRect(
              borderRadius: BorderRadius.circular(8),
              child: SizedBox(
                height: _height,
                child: Stack(children: [
                  for (var tx = left ~/ _tile; tx <= (left + _width) ~/ _tile; tx++)
                    for (var ty = top ~/ _tile; ty <= (top + _height) ~/ _tile; ty++)
                      Positioned(
                        left: tx * _tile - left,
                        top: ty * _tile - top,
                        width: _tile,
                        height: _tile,
                        child: Image.network(
                          'https://tile.openstreetmap.org/$_zoom/${tx % tiles}/$ty.png',
                          headers: const {'User-Agent': 'daksha-mobile'},
                          errorBuilder: (_, _, _) => ColoredBox(color: Theme.of(context).colorScheme.surfaceContainerHigh),
                        ),
                      ),
                  const Positioned(left: _width / 2 - 16, top: _height / 2 - 32, child: Icon(Icons.location_pin, size: 32, color: Colors.red)),
                  const Positioned(right: 2, bottom: 0, child: Text('© OpenStreetMap', style: TextStyle(fontSize: 8, color: Colors.black54))),
                ]),
              ),
            ),
            Padding(
              padding: const EdgeInsets.only(top: 4),
              child: Text(location.name ?? 'Open in Maps', maxLines: 1, overflow: TextOverflow.ellipsis, style: const TextStyle(fontSize: 12, fontWeight: FontWeight.w600)),
            ),
          ]),
        ),
      ),
    );
  }
}

/// Swipe a message to the right to reply to it.
class SwipeToReply extends StatefulWidget {
  const SwipeToReply({super.key, required this.onReply, required this.child});
  final VoidCallback? onReply;
  final Widget child;
  @override
  State<SwipeToReply> createState() => _SwipeToReplyState();
}

class _SwipeToReplyState extends State<SwipeToReply> {
  static const _trigger = 56.0;
  double _dx = 0;

  @override
  Widget build(BuildContext context) {
    if (widget.onReply == null) return widget.child;
    return GestureDetector(
      behavior: HitTestBehavior.translucent,
      onHorizontalDragUpdate: (d) => setState(() => _dx = (_dx + d.delta.dx).clamp(0.0, 80.0)),
      onHorizontalDragEnd: (_) {
        if (_dx >= _trigger) widget.onReply!();
        setState(() => _dx = 0);
      },
      onHorizontalDragCancel: () => setState(() => _dx = 0),
      child: Transform.translate(offset: Offset(_dx, 0), child: widget.child),
    );
  }
}
