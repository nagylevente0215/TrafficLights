/*
  Copyright 2024 Material Design Icons by Google
  Copyright 2024 V126 Bicycle Support for TrafficToolEssentials

  Licensed under the Apache License, Version 2.0 (the "License");
  you may not use this file except in compliance with the License.
  You may obtain a copy of the License at

      http://www.apache.org/licenses/LICENSE-2.0

  Unless required by applicable law or agreed to in writing, software
  distributed under the License is distributed on an "AS IS" BASIS,
  WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
  See the License for the specific language governing permissions and
  limitations under the License.
*/

import { SVGProps } from "react";

export default function Bicycle(props: SVGProps<SVGSVGElement>) {
  return (
    <>
      <svg xmlns="http://www.w3.org/2000/svg" width="100%" height="100%" viewBox="0 0 24 24" {...props}>
        <path fill="rgba(255, 255, 255, 0.9)" d="M5,18A4,4 0 0,1 1,14A4,4 0 0,1 5,10A4,4 0 0,1 9,14A4,4 0 0,1 5,18M5,12A2,2 0 0,0 3,14A2,2 0 0,0 5,16A2,2 0 0,0 7,14A2,2 0 0,0 5,12M19,18A4,4 0 0,1 15,14A4,4 0 0,1 19,10A4,4 0 0,1 23,14A4,4 0 0,1 19,18M19,12A2,2 0 0,0 17,14A2,2 0 0,0 19,16A2,2 0 0,0 21,14A2,2 0 0,0 19,12M12,4L13.5,7H10.5L12,4M12,6.5L11.5,8H14.2L15.2,10H8.8L9.2,9H6L5,11H8.2L6.8,14H8.8L10.2,11H15.8L17.2,14H19.2L17,10L16,8H18L17,6H13.5L12,6.5Z" />
      </svg>
    </>
  );
}
