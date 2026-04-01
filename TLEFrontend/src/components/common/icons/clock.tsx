/*
  The MIT License (MIT)
  Copyright (c) 2019-2024 The Bootstrap Authors
  Source: https://github.com/twbs/icons
*/

import { SVGProps } from "react";

export default function Clock(props: SVGProps<SVGSVGElement>) {
  return (
    <svg xmlns="http://www.w3.org/2000/svg" width="100%" height="100%" viewBox="0 0 16 16" {...props}>
      <path fill="rgba(255, 255, 255, 0.9)" d="M8 3.5a.5.5 0 0 0-1 0V9a.5.5 0 0 0 .252.434l3.5 2a.5.5 0 0 0 .496-.868L8 8.71V3.5z"/>
      <path fill="rgba(255, 255, 255, 0.9)" d="M8 16A8 8 0 1 0 8 0a8 8 0 0 0 0 16zm7-8A7 7 0 1 1 1 8a7 7 0 0 1 14 0z"/>
    </svg>
  );
}
