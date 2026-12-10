# Makefile for VR World Director A1 Landscape Poster
SHELL := /bin/zsh
TEX := xelatex
TARGET := poster

.PHONY: all preview clean

all: $(TARGET).pdf

$(TARGET).pdf: $(TARGET).tex
	$(TEX) -interaction=nonstopmode -halt-on-error $(TARGET).tex
	$(TEX) -interaction=nonstopmode -halt-on-error $(TARGET).tex

preview: $(TARGET).pdf
	gs -dNOPAUSE -dBATCH -sDEVICE=png16m -r150 -sOutputFile=$(TARGET)_preview.png $(TARGET).pdf

clean:
	rm -f $(TARGET).aux $(TARGET).log $(TARGET).out $(TARGET).fls $(TARGET).fdb_latexmk $(TARGET)_preview.png
