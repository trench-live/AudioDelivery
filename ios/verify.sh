#!/bin/bash
# Run with Apple's macOS SDK. No signing identity, Keychain or phone is needed.
set -euo pipefail
cd "$(dirname "$0")/.."
mkdir -p build/iphone
compiler=(xcrun --sdk macosx swiftc -swift-version 5 -parse-as-library
          -sdk "$(xcrun --sdk macosx --show-sdk-path)"
          -target "$(uname -m)-apple-macosx14.0")
"${compiler[@]}" ios/AudioDelivery/PlaybackBuffer.swift tests/PlaybackBufferTest.swift \
    -o build/iphone/test-playback
build/iphone/test-playback
"${compiler[@]}" ios/AudioDelivery/{DeviceNames,DeliveryClient,ReceiverProtocol,ReceivedStream,Bonjour,SenderLibrary,SenderRecovery,SourceLibrary,MediaChannel,PlaybackBuffer}.swift \
    tests/IOSReceiverTest.swift -o build/iphone/test-receiver
build/iphone/test-receiver
