"""Run at image build time so deployed requests never have to download model weights."""
from paddle_backend import engine

engine()
print('PaddleOCR models are ready.')
